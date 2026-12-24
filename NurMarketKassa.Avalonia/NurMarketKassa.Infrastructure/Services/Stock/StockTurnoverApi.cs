using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-17: восемь чисел оборотной ведомости (остаток на начало, приход, расход, остаток на конец — количество и сумма). Количества и суммы приходят ТОЛЬКО с сервера.
/// 2026-12-17 (ответ Умара): сервер пока отдаёт одно количество, без себестоимости — тогда суммы <c>null</c> и экран показывает «—»; касса себестоимость не считает.</summary>
public sealed record TurnoverSums(decimal OpeningQty, decimal? OpeningCost, decimal IncomingQty, decimal? IncomingCost,
    decimal OutgoingQty, decimal? OutgoingCost, decimal ClosingQty, decimal? ClosingCost, decimal? RevaluationCost = null)
{
    public static readonly TurnoverSums Zero = new(0, 0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>Сумма есть хотя бы в одном из полей. Нет права видеть закупку (costs_hidden) — все суммы null.</summary>
    public bool HasCost => OpeningCost is not null || IncomingCost is not null || OutgoingCost is not null || ClosingCost is not null || RevaluationCost is not null;

    private static decimal? Plus(decimal? a, decimal? b) => a is { } x && b is { } y ? x + y : null;

    /// <summary>Сложение чисел, которые уже дал сервер (итог по отобранным строкам); пересчёта цен здесь нет. Нет суммы хотя бы в одной строке — итог суммы тоже «неизвестно».</summary>
    public static TurnoverSums operator +(TurnoverSums a, TurnoverSums b) => new(
        a.OpeningQty + b.OpeningQty, Plus(a.OpeningCost, b.OpeningCost), a.IncomingQty + b.IncomingQty, Plus(a.IncomingCost, b.IncomingCost),
        a.OutgoingQty + b.OutgoingQty, Plus(a.OutgoingCost, b.OutgoingCost), a.ClosingQty + b.ClosingQty, Plus(a.ClosingCost, b.ClosingCost), Plus(a.RevaluationCost, b.RevaluationCost));
}

// 2026-12-17 (Умар, отчёт ТМЦ в бою): себестоимость — закупочная цена на момент движения; RevaluationCost — переоценка (цена между движениями менялась):
// opening + incoming − outgoing + revaluation = closing, поэтому «Переоценка» показывается всегда, иначе суммы не сходятся.

/// <summary>Разбивка прихода/расхода по виду операции (receipt, sale, writeoff, manual, other…): количество и сумма (сумма — если сервер её дал).</summary>
public sealed record TurnoverKind(string Kind, decimal Qty, decimal Cost);

public sealed record StockTurnoverRow(string ProductId, string Name, string Barcode, string Unit, string Category,
    TurnoverSums Sums, IReadOnlyList<TurnoverKind> Incoming, IReadOnlyList<TurnoverKind> Outgoing, bool NoCost = false, bool Negative = false);

/// <summary>Отчёт: строки и итог. <see cref="ServerTotals"/> — итог от сервера (null, если не прислал). <see cref="Complete"/> == false — период начинается раньше журнала движений
/// (<see cref="LedgerSince"/> — с какой даты журнал ведётся): остаток на начало может быть неточным. null — сервер об этом не сказал.</summary>
/// <param name="Truncated">2026-12-22 (повторный аудит 22.12): строки обрезаны — после <c>MaxPages</c> страниц сервер говорил «есть ещё»; окно пишет об этом.</param>
public sealed record StockTurnoverReport(IReadOnlyList<StockTurnoverRow> Rows, TurnoverSums? ServerTotals, bool? Complete = null, string? LedgerSince = null,
    bool CostsHidden = false, int? DeletedWithMovement = null, bool Truncated = false);

/// <summary>Что просим у сервера: период (даты по Бишкеку, конец дня включительно), id категории (с вложенными), текст поиска, «только с движением».</summary>
/// <param name="Progress">2026-12-18: после каждой страницы — сколько товаров уже загружено и сколько всего (count сервера, если прислал). Вызывается из фонового потока.</param>
public sealed record TurnoverQuery(DateTime From, DateTime To, string? CategoryId = null, string? Search = null, bool OnlyMoved = false, Action<int, int?>? Progress = null);

/// <summary>Название, штрихкод, единица и категория товара из каталога кассы (если сервер строку без них прислал).</summary>
public sealed record TurnoverProductInfo(string Name, string Barcode, string Unit, string Category);

/// <summary>
/// 2026-12-17 (магазины в конце года сдают отчёт по ТМЗ): GET api/main/stock/turnover/?date_from=&amp;date_to= (+ необязательно warehouse, category, search, product, only_moved=1, page, page_size до 500) — оборотная ведомость.
/// Окончательная форма (Умар, отчёт в бою, признак stock_turnover): строка product_id, name, barcode, unit, category, opening_/incoming_/outgoing_/closing_ qty и cost, revaluation_cost, no_cost, negative;
/// разбивка incoming {receipt, customer_return, transfer_in, inventory_surplus, manual, other} и outgoing {sale, writeoff, supplier_return, transfer_out, inventory_shortage, manual, other} — у каждого qty и cost;
/// totals — те же поля по всем товарам (с учётом фильтров сервера); complete, ledger_since, costs_hidden (нет права видеть закупку — все cost null), deleted_products_with_movement. Суммы не округлены — округляем при показе.
/// Разбор терпимый: понимает и короткую раннюю форму (opening/income/outcome/closing), число строкой или числом, нет поля — 0 (для сумм — «нет»).
/// Название и прочее, чего сервер не прислал, берётся из каталога кассы по id товара (<see cref="Enrich"/>).
/// </summary>
public static class StockTurnoverApi
{
    private const int PageSize = 500;
    internal const int MaxPages = 60;

    private static NurMarketApiClient Client(NurMarketApiClient? api) =>
        api ?? (ServerLoyalty.ApiProvider?.Invoke() is { } a && !string.IsNullOrEmpty(a.AccessToken) ? a : throw new ApiException("Нет входа в NurCRM.", 401));

    /// <summary>Каталог кассы по id товара: плитка из <see cref="CatalogCacheService"/>; нет товара — null.</summary>
    public static TurnoverProductInfo? CatalogLookup(string id)
    {
        var p = CatalogCacheService.FindProductById(id);
        return p is null ? null : new TurnoverProductInfo(p.Title ?? "", p.Barcode ?? "", p.Unit ?? "", p.Category ?? "");
    }

    /// <summary>Весь отчёт за период (страницы подряд). null — сервер такого запроса не знает (404/405/501). <paramref name="lookup"/> — откуда брать название и прочее, если сервер не прислал (по умолчанию каталог кассы).</summary>
    public static async Task<StockTurnoverReport?> FetchAsync(DateTime from, DateTime to, string? category = null, string? search = null, NurMarketApiClient? api = null, CancellationToken ct = default,
        Func<string, TurnoverProductInfo?>? lookup = null, bool onlyMoved = false, Action<int, int?>? progress = null)
    {
        var rows = new List<StockTurnoverRow>();
        TurnoverSums? totals = null;
        bool? complete = null;
        string? since = null;
        var hidden = false;
        int? deleted = null;
        var truncated = false;
        for (var page = 1; page <= MaxPages; page++)
        {
            var query = new Dictionary<string, string>
            {
                ["date_from"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["date_to"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["page"] = page.ToString(CultureInfo.InvariantCulture),
                ["page_size"] = PageSize.ToString(CultureInfo.InvariantCulture),
            };
            // фильтры считает сервер (тогда и totals по ним): category — id категории (с вложенными), search — текст, only_moved=1 — только с движением
            if (!string.IsNullOrWhiteSpace(category)) query["category"] = category.Trim();
            if (!string.IsNullOrWhiteSpace(search)) query["search"] = search.Trim();
            if (onlyMoved) query["only_moved"] = "1";
            JsonElement d;
            try
            {
                d = await Client(api).RequestAsync(HttpMethod.Get, "api/main/stock/turnover/", null, query, ct, TimeSpan.FromSeconds(60)).ConfigureAwait(false);
            }
            catch (ApiException ex) when (page == 1 && ex.StatusCode is 404 or 405 or 501)
            {
                return null;
            }
            var part = ParseRows(d);
            rows.AddRange(part);
            totals ??= ParseTotals(d);
            if (ParseComplete(d) is { } c)
                complete = complete == false ? false : c;
            since ??= ParseLedgerSince(d);
            hidden |= ParseFlag(d, "costs_hidden") == true;
            if (ParseDeleted(d) is { } del)
                deleted = Math.Max(deleted ?? 0, del);
            progress?.Invoke(rows.Count, Number(d, "count") is { } total ? (int)total : null); // 2026-12-18: окно пишет «N из M товаров» — 32 страницы грузятся ~20 с
            if (!HasNextPage(d, rows.Count, part.Count))
                break;
            if (page == MaxPages)
            {
                truncated = true; // 2026-12-22: дальше страницы есть, но предел — строки обрезаны, а не «всё»
                PosLogger.Log($"Отчёт по ТМЗ обрезан на {rows.Count} строках (предел {MaxPages} страниц).", "WARNING");
            }
        }
        return new StockTurnoverReport(Enrich(rows, lookup ?? CatalogLookup), totals, complete, since, hidden, deleted, truncated);
    }

    /// <summary>Категории компании с id (GET api/main/categories/) — для фильтра отчёта: серверу нужен id категории (с вложенными).</summary>
    public static async Task<IReadOnlyList<PromotionRef>> CategoriesAsync(NurMarketApiClient? api = null, CancellationToken ct = default) =>
        await new PromotionsApi(Client(api)).CategoriesAsync(ct).ConfigureAwait(false);

    /// <summary>Подставить из каталога то, чего сервер не прислал (название, штрихкод, единица, категория). Присланное сервером не трогаем.</summary>
    public static List<StockTurnoverRow> Enrich(IEnumerable<StockTurnoverRow> rows, Func<string, TurnoverProductInfo?> lookup)
    {
        var res = new List<StockTurnoverRow>();
        foreach (var r in rows)
        {
            if (r.Name.Length > 0 && r.Barcode.Length > 0 && r.Unit.Length > 0 && r.Category.Length > 0)
            {
                res.Add(r);
                continue;
            }
            TurnoverProductInfo? info = null;
            try { info = r.ProductId.Length > 0 ? lookup(r.ProductId) : null; }
            catch { /* каталог недоступен — оставляем как есть */ }
            res.Add(info is null ? r : r with
            {
                Name = r.Name.Length > 0 ? r.Name : info.Name,
                Barcode = r.Barcode.Length > 0 ? r.Barcode : info.Barcode,
                Unit = r.Unit.Length > 0 ? r.Unit : info.Unit,
                Category = r.Category.Length > 0 ? r.Category : info.Category,
            });
        }
        return res;
    }

    /// <summary>Есть ли следующая страница: next в ответе, иначе count/размер страницы; обычный массив — одна страница.</summary>
    internal static bool HasNextPage(JsonElement d, int loaded, int partCount)
    {
        if (d.ValueKind != JsonValueKind.Object || partCount == 0)
            return false;
        if (d.TryGetProperty("next", out var next))
            return next.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(next.GetString());
        if (Number(d, "count") is { } count)
            return loaded < count && partCount >= (Number(d, "page_size") is { } ps && ps > 0 ? (int)ps : PageSize);
        return false;
    }

    /// <summary>complete из ответа: true/false (или строка "true"/"false"); нет — null.</summary>
    public static bool? ParseComplete(JsonElement d) => ParseFlag(d, "complete");

    /// <summary>Число удалённых товаров с движением (deleted_products_with_movement), которых в отчёте нет; нет поля — null.</summary>
    public static int? ParseDeleted(JsonElement d) => Number(d, "deleted_products_with_movement") is { } n ? (int)Math.Max(0, n) : null;

    /// <summary>Булево поле ответа (true/false, число 0/1 или строка); нет — null.</summary>
    public static bool? ParseFlag(JsonElement d, string name)
    {
        if (d.ValueKind != JsonValueKind.Object || !d.TryGetProperty(name, out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(v.GetString(), out var b) => b,
            JsonValueKind.Number when v.TryGetInt32(out var n) => n != 0,
            _ => null,
        };
    }

    /// <summary>ledger_since из ответа (дата или дата-время строкой); нет — null.</summary>
    public static string? ParseLedgerSince(JsonElement d) => Text(d, "ledger_since") is { Length: > 0 } s ? s : null;

    /// <summary>Разбор одной страницы: results / items / обычный массив.</summary>
    public static List<StockTurnoverRow> ParseRows(JsonElement d)
    {
        var res = new List<StockTurnoverRow>();
        var arr = d;
        if (d.ValueKind == JsonValueKind.Object)
            foreach (var k in new[] { "results", "items", "rows", "products" })
                if (d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array)
                {
                    arr = v;
                    break;
                }
        if (arr.ValueKind != JsonValueKind.Array)
            return res;
        foreach (var e in arr.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object)
                continue;
            // товар может прийти вложенным объектом {id,name,…} в поле product
            var p = e.TryGetProperty("product", out var pv) && pv.ValueKind == JsonValueKind.Object ? pv : default;
            var id = Text(e, "product_id", "id", "product");
            if (id.Length == 0)
                id = Text(p, "id", "product_id");
            var name = Text(e, "product_name", "name", "title");
            if (name.Length == 0)
                name = Text(p, "name", "title");
            if (id.Length == 0 && name.Length == 0)
                continue;
            var barcode = Text(e, "barcode", "code");
            if (barcode.Length == 0)
                barcode = Text(p, "barcode", "code");
            var unit = Text(e, "unit", "unit_name");
            if (unit.Length == 0)
                unit = Text(p, "unit", "unit_name");
            var category = Category(e);
            if (category.Length == 0)
                category = Category(p);
            res.Add(new StockTurnoverRow(id, name, barcode, unit, category, ParseSums(e), Breakdown(e, "incoming"), Breakdown(e, "outgoing"),
                ParseFlag(e, "no_cost") == true, ParseFlag(e, "negative") == true));
        }
        return res;
    }

    /// <summary>Итог от сервера: объект totals / total / summary на верхнем уровне; нет — null.</summary>
    public static TurnoverSums? ParseTotals(JsonElement d)
    {
        if (d.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var k in new[] { "totals", "total", "summary" })
            if (d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Object)
                return ParseSums(v);
        return null;
    }

    // Настоящая форма (ответ Умара 17.12): opening / income / outcome / closing — количество. Запасные имена: *_qty, incoming/outgoing; суммы — *_cost, нет — null («—»).
    private static TurnoverSums ParseSums(JsonElement e) => new(
        Number(e, "opening", "opening_qty") ?? 0, Number(e, "opening_cost", "opening_sum", "opening_amount"),
        Number(e, "income", "incoming", "incoming_qty") ?? 0, Number(e, "income_cost", "incoming_cost", "income_sum", "income_amount"),
        Number(e, "outcome", "outgoing", "outgoing_qty") ?? 0, Number(e, "outcome_cost", "outgoing_cost", "outcome_sum", "outcome_amount"),
        Number(e, "closing", "closing_qty") ?? 0, Number(e, "closing_cost", "closing_sum", "closing_amount"),
        Number(e, "revaluation_cost", "revaluation"));

    /// <summary>Разбивка по видам: объект {вид:{qty,cost}} или массив [{kind,qty,cost}]; число вместо объекта = только количество. Нулевые виды отбрасываем.</summary>
    private static List<TurnoverKind> Breakdown(JsonElement e, string name)
    {
        var res = new List<TurnoverKind>();
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v))
            return res;
        if (v.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in v.EnumerateObject())
            {
                var item = p.Value.ValueKind == JsonValueKind.Object
                    ? new TurnoverKind(p.Name, Number(p.Value, "qty", "quantity") ?? 0, Number(p.Value, "cost", "sum", "amount") ?? 0)
                    : new TurnoverKind(p.Name, Scalar(p.Value) ?? 0, 0);
                if (item.Qty != 0 || item.Cost != 0)
                    res.Add(item);
            }
        }
        else if (v.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in v.EnumerateArray())
            {
                if (x.ValueKind != JsonValueKind.Object)
                    continue;
                var kind = Text(x, "kind", "type", "name");
                var item = new TurnoverKind(kind, Number(x, "qty", "quantity") ?? 0, Number(x, "cost", "sum", "amount") ?? 0);
                if (kind.Length > 0 && (item.Qty != 0 || item.Cost != 0))
                    res.Add(item);
            }
        }
        return res;
    }

    private static string Category(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object)
            return "";
        foreach (var k in new[] { "category", "category_name" })
            if (e.TryGetProperty(k, out var v))
            {
                if (v.ValueKind == JsonValueKind.Object)
                    return Text(v, "name", "title");
                if (v.ValueKind == JsonValueKind.String)
                    return (v.GetString() ?? "").Trim();
            }
        return "";
    }

    private static string Text(JsonElement o, params string[] names)
    {
        if (o.ValueKind != JsonValueKind.Object)
            return "";
        foreach (var n in names)
            if (o.TryGetProperty(n, out var v))
            {
                var s = v.ValueKind switch { JsonValueKind.String => v.GetString() ?? "", JsonValueKind.Number => v.GetRawText(), _ => "" };
                if (s.Trim().Length > 0)
                    return s.Trim();
            }
        return "";
    }

    private static decimal? Number(JsonElement o, params string[] names)
    {
        foreach (var n in names)
            if (o.ValueKind == JsonValueKind.Object && o.TryGetProperty(n, out var v) && Scalar(v) is { } d)
                return d;
        return null;
    }

    private static decimal? Scalar(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.Number)
            return v.TryGetDecimal(out var d) ? d : (decimal)v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && decimal.TryParse((v.GetString() ?? "").Trim().Replace(',', '.').Replace(" ", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
            return s;
        return null;
    }
}
