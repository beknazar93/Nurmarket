using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services.Api;

// 2026-12-05 («История товара», сравнение с UMAG п. 1 и 2): только чтение (GET). Схемы — в открытом swagger (app.nurcrm.kg/swagger/):
//   GET api/main/products/{id}/change-history/?page=N → {count, page, page_size, results:[{id, at, op, product_id, product_name, changes:{поле:[было, стало] | значение}, changes_names, user_name, source, source_label, ip}]}
//   GET api/main/products/{id}/history/?page=N&page_size=M&date_from&date_to&type&movement_type → {count, results:[{id, at, type, qty_delta, price, doc_number, doc_id, user, branch, before, after, reason, is_defect, movement_type, movement_label, name_before, name_after}]}
//   GET api/main/products/{id}/monthly/?months=N → {timezone, date_from, months:[{month:"ГГГГ-ММ", receipts:{qty, sum}, sales:{qty, sum}, returns:{qty, sum}}]}
// Без права на закупку сервер сам отдаёт price/sum/reason = null и убирает закупку из журнала; касса всё равно скрывает своё по правам (защита с двух сторон).

/// <summary>Одно поле записи журнала: у правки — «было» и «стало» (<see cref="IsPair"/>), у создания/удаления — значение на тот момент (<see cref="After"/>).
/// <see cref="Named"/> — категория/бренд/поставщик уже названиями (сервер прислал changes_names), справочник не нужен.</summary>
public sealed record ProductChangeValue(string Field, bool IsPair, JsonElement? Before, JsonElement? After, bool Named = false);

public sealed record ProductChange(string Id, DateTimeOffset At, string Op, IReadOnlyList<ProductChangeValue> Changes, string UserName, string SourceLabel, string Ip, string Source = "");

/// <summary>Одна операция по товару. Числа null — сервер их не прислал или скрыл (ничего не досчитываем). <see cref="Id"/> — постоянный id строки (у старого сервера пусто).</summary>
public sealed record ProductMovement(DateTimeOffset At, string Type, double? Quantity, double? Price, string DocNumber, string User, string Branch,
    double? Before, double? After, string Reason, bool IsDefect, string MovementLabel, string NameBefore, string NameAfter, string Id = "", string MovementType = "");

/// <summary>Страница истории. <see cref="Received"/> — сколько строк прислал сервер (с неразобранными), <see cref="Count"/> — всего по его словам (-1 — не сказал).</summary>
public sealed record ProductHistoryPage<T>(IReadOnlyList<T> Rows, int Received, int Count, bool HasNext)
{
    public bool HasMore(int receivedBefore) => Received > 0 && (Count >= 0 ? receivedBefore + Received < Count : HasNext);
}

/// <summary>Справочник, по которому код в журнале превращается в название.</summary>
public enum ProductHistoryRef { Category, Brand, Supplier }

public interface IProductHistorySource
{
    Task<ProductHistoryPage<ProductChange>> ChangesAsync(string productId, int page, CancellationToken ct);

    /// <summary><paramref name="group"/> — отбор по виду на сервере (<see cref="ProductMovementGroup.All"/> — без отбора).</summary>
    Task<ProductHistoryPage<ProductMovement>> MovementsAsync(string productId, int page, int pageSize, DateTime? from, ProductMovementGroup group, CancellationToken ct);

    /// <summary>Помесячная сводка сервера, старые месяцы первыми; null — ответ непонятной формы (тогда считаем на кассе по операциям).</summary>
    Task<IReadOnlyList<ProductMonthSales>?> MonthlyAsync(string productId, int months, CancellationToken ct);

    Task<IReadOnlyDictionary<string, string>> NamesAsync(ProductHistoryRef kind, CancellationToken ct);
}

public sealed class ProductHistoryApi(NurMarketApiClient api) : IProductHistorySource
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public async Task<ProductHistoryPage<ProductChange>> ChangesAsync(string productId, int page, CancellationToken ct)
    {
        var query = new Dictionary<string, string> { ["page"] = Math.Max(1, page).ToString(CultureInfo.InvariantCulture) };
        var data = await api.RequestAsync(HttpMethod.Get, $"api/main/products/{Uri.EscapeDataString(productId)}/change-history/", null, query, ct, Timeout).ConfigureAwait(false);
        return ParseChanges(data);
    }

    public async Task<ProductHistoryPage<ProductMovement>> MovementsAsync(string productId, int page, int pageSize, DateTime? from, ProductMovementGroup group, CancellationToken ct)
    {
        var query = new Dictionary<string, string>
        {
            ["page"] = Math.Max(1, page).ToString(CultureInfo.InvariantCulture),
            ["page_size"] = Math.Clamp(pageSize, 1, 200).ToString(CultureInfo.InvariantCulture),
        };
        if (from is { } f)
            query["date_from"] = f.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var (types, movementTypes) = ProductHistoryText.ServerFilter(group);
        if (types.Length > 0)
            query["type"] = types;
        if (movementTypes.Length > 0)
            query["movement_type"] = movementTypes;
        var data = await api.RequestAsync(HttpMethod.Get, $"api/main/products/{Uri.EscapeDataString(productId)}/history/", null, query, ct, Timeout).ConfigureAwait(false);
        return ParseMovements(data);
    }

    public async Task<IReadOnlyList<ProductMonthSales>?> MonthlyAsync(string productId, int months, CancellationToken ct)
    {
        var query = new Dictionary<string, string> { ["months"] = Math.Clamp(months, 1, 36).ToString(CultureInfo.InvariantCulture) };
        var data = await api.RequestAsync(HttpMethod.Get, $"api/main/products/{Uri.EscapeDataString(productId)}/monthly/", null, query, ct, Timeout).ConfigureAwait(false);
        return ParseMonthly(data, months);
    }

    /// <summary>Разбор помесячной сводки. null — не то, что ждём (нет месяцев, их не столько или не подряд, нет количества продаж или возвратов):
    /// тогда лучше посчитать по операциям, чем показать выдуманные нули. Сумма null (скрыта правами) так и остаётся null.</summary>
    public static IReadOnlyList<ProductMonthSales>? ParseMonthly(JsonElement data, int expected)
    {
        var rows = data;
        if (data.ValueKind == JsonValueKind.Object && !data.TryGetProperty("months", out rows) && !data.TryGetProperty("results", out rows))
            return null;
        if (rows.ValueKind != JsonValueKind.Array)
            return null;
        var list = new List<ProductMonthSales>();
        foreach (var x in rows.EnumerateArray())
        {
            var month = Str(x, "month");
            if (month.Length < 7 || !DateTime.TryParseExact(month[..7], "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                return null;
            JsonElement Part(string name) => x.TryGetProperty(name, out var p) ? p : default;
            var (sales, returns, receipts) = (Part("sales"), Part("returns"), Part("receipts"));
            if (Num(sales, "qty") is not { } sold || Num(returns, "qty") is not { } back)
                return null;
            list.Add(new ProductMonthSales(at.Year, at.Month, sold, back, true, true, Num(sales, "sum"), Num(returns, "sum"), Num(receipts, "qty"), Num(receipts, "sum")));
        }
        list = list.OrderBy(x => x.Year).ThenBy(x => x.Month).ToList();
        if (list.Count != expected || list.Where((x, i) => new DateTime(x.Year, x.Month, 1) != new DateTime(list[0].Year, list[0].Month, 1).AddMonths(i)).Any())
            return null;
        return list;
    }

    public async Task<IReadOnlyDictionary<string, string>> NamesAsync(ProductHistoryRef kind, CancellationToken ct)
    {
        var path = kind switch
        {
            ProductHistoryRef.Category => "api/main/categories/",
            ProductHistoryRef.Brand => "api/main/brands/",
            _ => "api/main/clients/",
        };
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var page = 1; page <= 30; page++)
        {
            var query = new Dictionary<string, string> { ["page"] = page.ToString(CultureInfo.InvariantCulture), ["page_size"] = "300" };
            if (kind == ProductHistoryRef.Supplier)
                query["type"] = "suppliers";
            var data = await api.RequestAsync(HttpMethod.Get, path, null, query, ct, Timeout).ConfigureAwait(false);
            foreach (var x in Rows(data))
            {
                var id = Str(x, "id");
                var name = Str(x, "name") is { Length: > 0 } n ? n : Str(x, "full_name") is { Length: > 0 } full ? full : Str(x, "llc");
                if (id.Length > 0 && name.Length > 0)
                    names[id] = name;
            }
            if (!HasNextLink(data))
                break;
        }
        return names;
    }

    public static ProductHistoryPage<ProductChange> ParseChanges(JsonElement data)
    {
        var list = new List<ProductChange>();
        var received = 0;
        foreach (var x in Rows(data))
        {
            received++;
            if (x.ValueKind != JsonValueKind.Object || Date(Str(x, "at")) is not { } at)
                continue;
            var op = Str(x, "op");
            var snapshot = IsSnapshot(op) || op == "import";
            var values = new List<ProductChangeValue>();
            // 2026-12-05: новый сервер присылает changes_names (и в changes без refs=ids тоже названия); у старого там коды — названия ищем в справочниках.
            var hasNames = x.TryGetProperty("changes_names", out var names) && names.ValueKind == JsonValueKind.Object;
            if (x.TryGetProperty("changes", out var changes) && changes.ValueKind == JsonValueKind.Object)
                foreach (var p in changes.EnumerateObject())
                {
                    var named = hasNames && p.Name is "category_id" or "brand_id" or "client_id";
                    var value = named && names.TryGetProperty(p.Name, out var n) && n.ValueKind != JsonValueKind.Null ? n : p.Value;
                    values.Add(!snapshot && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 2
                        ? new ProductChangeValue(p.Name, true, value[0].Clone(), value[1].Clone(), named)
                        : new ProductChangeValue(p.Name, false, null, value.Clone(), named));
                }
            var id = Str(x, "id");
            list.Add(new ProductChange(id.Length > 0 ? id : $"{Str(x, "at")}|{op}|{received}", at, op, values, Str(x, "user_name"), Str(x, "source_label"), Str(x, "ip"), Str(x, "source")));
        }
        return new ProductHistoryPage<ProductChange>(list, received, Count(data), HasNextLink(data));
    }

    /// <summary>Создание/удаление (и добавление/удаление штрихкода, фото) — не «было → стало», а значения на тот момент.</summary>
    public static bool IsSnapshot(string op) =>
        op is "create" or "delete" || op.EndsWith("_insert", StringComparison.Ordinal) || op.EndsWith("_delete", StringComparison.Ordinal);

    /// <summary>Пока листали, появились новые операции — страницы сдвинулись, и первые строки новой страницы уже загружены: убираем их,
    /// чтобы операция не попала в список и в сумму месяца дважды. Повтор узнаётся по постоянному id строки; без id (старый сервер) —
    /// по совпадению всей строки, а сколько сдвинулось, видно по выросшему «всего».</summary>
    public static ProductHistoryPage<ProductMovement> SkipShifted(IReadOnlyCollection<ProductMovement> loaded, ProductHistoryPage<ProductMovement> page, int countBefore)
    {
        var shift = countBefore >= 0 ? page.Count - countBefore : 0;
        var skip = 0;
        while (skip < shift && skip < page.Rows.Count && page.Rows[skip].Id.Length == 0 && loaded.Contains(page.Rows[skip]))
            skip++;
        var ids = loaded.Select(m => m.Id).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
        var rows = page.Rows.Where((m, i) => m.Id.Length > 0 ? !ids.Contains(m.Id) : i >= skip).ToList();
        return rows.Count == page.Rows.Count ? page : page with { Rows = rows };
    }

    public static ProductHistoryPage<ProductMovement> ParseMovements(JsonElement data)
    {
        var list = new List<ProductMovement>();
        var received = 0;
        foreach (var x in Rows(data))
        {
            received++;
            if (x.ValueKind != JsonValueKind.Object || Date(Str(x, "at")) is not { } at || Str(x, "type") is not { Length: > 0 } type)
                continue;
            var branch = x.TryGetProperty("branch", out var b) && b.ValueKind == JsonValueKind.Object ? Str(b, "name") : Str(x, "branch");
            list.Add(new ProductMovement(at, type, Num(x, "qty_delta"), Num(x, "price"), Str(x, "doc_number"), Str(x, "user"), Guid.TryParse(branch, out _) ? "" : branch,
                Num(x, "before"), Num(x, "after"), Str(x, "reason"), x.TryGetProperty("is_defect", out var d) && d.ValueKind == JsonValueKind.True,
                Str(x, "movement_label"), Str(x, "name_before"), Str(x, "name_after"), Str(x, "id"), Str(x, "movement_type")));
        }
        return new ProductHistoryPage<ProductMovement>(list, received, Count(data), HasNextLink(data));
    }

    private static IEnumerable<JsonElement> Rows(JsonElement data)
    {
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array)
            return r.EnumerateArray();
        return data.ValueKind == JsonValueKind.Array ? data.EnumerateArray() : Enumerable.Empty<JsonElement>();
    }

    private static int Count(JsonElement data) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var n) ? n : -1;

    private static bool HasNextLink(JsonElement data) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty("next", out var n) && n.ValueKind == JsonValueKind.String;

    private static string Str(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v))
            return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString()?.Trim() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            _ => "",
        };
    }

    private static double? Num(JsonElement e, string name) =>
        Str(e, name) is { Length: > 0 } s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static DateTimeOffset? Date(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) ? d : null;
}
