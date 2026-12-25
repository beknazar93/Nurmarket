using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Партия товара (<c>GET products/{id}/batches/</c>): приход, остаток, себестоимость, срок, номер партии, поставщик.</summary>
public sealed record StockBatch(string Id, double QtyIn, double QtyLeft, double? UnitCost, DateTime? ExpiresAt, DateTime? ProducedAt, string LotNo, string Supplier, DateTime? ReceivedAt, string Kind,
    // 2026-12-07: из какой строки прихода партия, консигнация и сколько из неё ушло (sold_qty = всё ушедшее: продажи, списания, возвраты поставщику); у старых партий пусто.
    string ReceiptItemId = "", bool Consignment = false, double? SoldQty = null,
    // 2026-12-20 (предложение Умара): итоги партии за период — продано, списано, выручка, себестоимость, прибыль (если сервер их отдал; null — нет, собираем из чеков).
    double? SalesQty = null, double? WriteoffQty = null, decimal? Revenue = null, decimal? Cogs = null, decimal? GrossProfit = null) // 2026-12-21: деньги отчёта — decimal
{
    /// <summary>Просрочена: срок раньше сегодняшнего дня и в партии что-то осталось.</summary>
    public bool IsExpired(DateTime today) => ExpiresAt is { } e && e.Date < today.Date && QtyLeft > 0.0005;

    /// <summary>Скоро истекает: срок не позже чем через <see cref="ServerStock.ExpiringDays"/> дней (и ещё не прошёл).</summary>
    public bool IsExpiring(DateTime today) => ExpiresAt is { } e && e.Date >= today.Date && (e.Date - today.Date).TotalDays <= ServerStock.ExpiringDays && QtyLeft > 0.0005;
}

/// <summary>2026-12-21 (ответ Умара): строка отчёта <c>GET analytics/batches/</c> — одна партия за период. <c>BatchId == null</c> — продано без партии (закупка из чека).
/// <c>Cogs</c>/<c>GrossProfit</c> null — нет права видеть закупку («неизвестно», не 0).</summary>
public sealed record BatchProfitServerRow(string? BatchId, string ProductId, string ProductName, string Category, string? SupplierId, DateTime? ReceivedAt, decimal? UnitCost,
    double QtyIn, double QtyLeft, double SalesQty, decimal? Revenue, decimal? Cogs, decimal? GrossProfit, decimal? MarginPercent); // 2026-12-21: деньги отчёта — decimal, количества — double

/// <summary>Страница отчёта: строки, итоги по всем строкам (не по странице), число строк и страниц.</summary>
public sealed record BatchProfitServerPage(IReadOnlyList<BatchProfitServerRow> Rows, decimal? TotalRevenue, decimal? TotalCogs, decimal? TotalProfit, double? TotalSalesQty, int? Count, int PageSize);

/// <summary>Резерв товара (<c>GET reservations/</c>).</summary>
public sealed record StockReservation(string Id, string ProductId, string ProductName, double Qty, string Comment, DateTime? ExpiresAt, DateTime? CreatedAt, string Status);

/// <summary>Кусок строки чека, взятый из партии (<c>allocations[]</c> строки <c>GET pos/sales/{id}/</c>).</summary>
public sealed record SaleAllocation(string BatchId, double Qty, double? UnitCost, DateTime? ExpiresAt, string LotNo);

/// <summary>Настройки склада компании (<c>GET settings/stock/</c>). Касса только читает; включает их владелец на сервере (<c>PUT</c> из кассы не вызывается).</summary>
// 2026-12-23 (выкатка сервера 24.12): CarcassesShared — settings/stock/ carcasses_shared (туши «общий вес», включает владелец; по умолчанию выключено).
// 2026-12-25 (ответ бэкенда #0019a): NegativeSalePin — settings/stock/ negative_sale_pin (продажа в минус кассиром только по PIN владельца/админа; по умолчанию выключено).
public sealed record StockPolicies(string CostingMethod, bool Batches, string ExpiredSalePolicy, string ReservedSalePolicy, string NegativeStockPolicy = "", bool CarcassesShared = false,
    bool NegativeSalePin = false)
{
    public const string Allow = "allow", Warn = "warn", Block = "block";
}

/// <summary>Строка отчёта «Скоро истекает» (<c>GET stock/expiring/</c>): по партиям. 2026-12-03: + партия и её номер (уведомления программы владельца).</summary>
public sealed record StockExpiringRow(string ProductId, string Name, DateTime Date, int DaysLeft, bool Expired, double Quantity, string BatchId = "", string LotNo = "");

public enum StockSaleDecision { Ok, Warn, Block }

/// <summary>
/// 2026-11-19 (ответ бэкенда «склад К-4 К-5 К-8 и ELQR», раздел 1): разбор ответов склада «10 из 10» — партии, резервы, allocations, настройки, 409 insufficient_available.
/// Всё включается ПРИЗНАКАМИ capabilities (stock_batches, costing_fifo, expiry_batches, expired_sale_policy, reservations): без признака ничего не показывается
/// и не отправляется — касса и программа владельца ведут себя как раньше.
/// </summary>
public static class ServerStock
{
    /// <summary>«Скоро истекает» — срок в ближайшие 30 дней.</summary>
    public const int ExpiringDays = 30;

    public static bool BatchesOn => ServerCapabilities.Has(ServerCapabilities.StockBatches);
    /// <summary>2026-12-21: сервер сам считает прибыль по партиям (analytics/batches/); нет признака — собираем из чеков (запасной путь).</summary>
    public static bool BatchProfitOn => ServerCapabilities.Has(ServerCapabilities.BatchProfit);
    /// <summary>Поля «Срок годности» и «Партия №» в строке прихода: сервер принимает expires_at/produced_at/shelf_life_days/lot_no.</summary>
    public static bool ExpiryFieldsOn => ServerCapabilities.Has(ServerCapabilities.ExpiryBatches) || ServerCapabilities.Has(ServerCapabilities.StockBatches);
    public static bool FifoOn => ServerCapabilities.Has(ServerCapabilities.CostingFifo);
    public static bool ReservationsOn => ServerCapabilities.Has(ServerCapabilities.Reservations);

    // ───────────── разбор ─────────────

    public static List<StockBatch> ParseBatches(JsonElement d)
    {
        var list = new List<StockBatch>();
        foreach (var b in Rows(d, "batches"))
            list.Add(new StockBatch(
                Str(b, "id"),
                Num(b, "qty_in") ?? 0,
                Num(b, "qty_left") ?? 0,
                Num(b, "unit_cost"),
                Date(b, "expires_at"),
                Date(b, "produced_at"),
                Str(b, "lot_no"),
                Named(b, "supplier"),
                Date(b, "received_at") ?? Date(b, "created_at"),
                Str(b, "kind"),
                Str(b, "receipt_item_id"),
                b.ValueKind == JsonValueKind.Object && b.TryGetProperty("consignment", out var c) && c.ValueKind == JsonValueKind.True,
                Num(b, "sold_qty"),
                Num(b, "sales_qty"), Num(b, "writeoff_qty"), Dec(b, "revenue"), Dec(b, "cogs"), Dec(b, "gross_profit")));
        // Сортировка по сроку: ближайший (в том числе просроченный) — первым, без срока — в конце, потом по приходу.
        return list.OrderBy(x => x.ExpiresAt ?? DateTime.MaxValue).ThenBy(x => x.ReceivedAt ?? DateTime.MaxValue).ToList();
    }

    /// <summary>Страница <c>analytics/batches/</c>: массив results (или голый массив) + totals. Терпимо к недостающим полям.</summary>
    public static BatchProfitServerPage ParseBatchProfitPage(JsonElement d)
    {
        var rows = new List<BatchProfitServerRow>();
        foreach (var r in Rows(d, "rows"))
        {
            var batchId = Str(r, "batch_id");
            rows.Add(new BatchProfitServerRow(
                batchId.Length > 0 ? batchId : null, Str(r, "product_id"), Str(r, "product_name"), Str(r, "category"),
                Str(r, "supplier_id") is { Length: > 0 } sid ? sid : null, Date(r, "received_at"), Dec(r, "unit_cost"),
                Num(r, "qty_in") ?? 0, Num(r, "qty_left") ?? 0, Num(r, "sales_qty") ?? 0, Dec(r, "revenue"), Dec(r, "cogs"), Dec(r, "gross_profit"), Dec(r, "margin_percent")));
        }
        JsonElement totals = default;
        if (d.ValueKind == JsonValueKind.Object && d.TryGetProperty("totals", out var t) && t.ValueKind == JsonValueKind.Object)
            totals = t;
        var count = d.ValueKind == JsonValueKind.Object && Num(d, "count") is { } c ? (int?)c : null;
        var pageSize = d.ValueKind == JsonValueKind.Object && Num(d, "page_size") is { } ps ? (int)ps : 0;
        return new BatchProfitServerPage(rows, Dec(totals, "revenue"), Dec(totals, "cogs"), Dec(totals, "gross_profit"), Num(totals, "sales_qty"), count, pageSize);
    }

    public static List<StockReservation> ParseReservations(JsonElement d)
    {
        var list = new List<StockReservation>();
        foreach (var r in Rows(d, "reservations"))
        {
            var product = r.ValueKind == JsonValueKind.Object && r.TryGetProperty("product", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;
            var pid = product.ValueKind == JsonValueKind.Object ? Str(product, "id") : Str(r, "product_id") is { Length: > 0 } x ? x : Str(r, "product");
            var name = product.ValueKind == JsonValueKind.Object ? Str(product, "name") : Str(r, "product_name");
            list.Add(new StockReservation(Str(r, "id"), pid, name, Num(r, "qty") ?? Num(r, "quantity") ?? 0, Str(r, "comment"), Date(r, "expires_at"), Date(r, "created_at"), Str(r, "status")));
        }
        return list;
    }

    /// <summary><c>allocations</c> строки проданного чека; нет поля (старый сервер или партии выключены) — пусто.</summary>
    public static List<SaleAllocation> ParseAllocations(JsonElement line)
    {
        var list = new List<SaleAllocation>();
        if (line.ValueKind == JsonValueKind.Object && line.TryGetProperty("allocations", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var a in arr.EnumerateArray())
                if (a.ValueKind == JsonValueKind.Object)
                    list.Add(new SaleAllocation(Str(a, "batch_id"), Num(a, "qty") ?? 0, Num(a, "unit_cost"), Date(a, "expires_at"), Str(a, "lot_no")));
        return list;
    }

    /// <summary>Себестоимость строки по партиям: сумма qty × unit_cost; null — стоимости нет ни у одной части.</summary>
    public static double? AllocationsCost(IReadOnlyList<SaleAllocation> list) =>
        list.Any(a => a.UnitCost is not null) ? list.Sum(a => a.Qty * (a.UnitCost ?? 0)) : null;

    /// <summary>Отчёт <c>stock/expiring/</c>: массив или {results|items|products: [...]}; строка — товар, срок (expires_at/expiration_date/expiry), остаток. null — форма ответа не распознана.</summary>
    public static List<StockExpiringRow>? ParseExpiring(JsonElement d, DateTime today) =>
        ParseExpiringRaw(d, today) is { } rows ? GroupExpiring(rows) : null;

    /// <summary>Строки одной страницы <c>stock/expiring/</c> без склейки по товару (склейка — <see cref="GroupExpiring"/> после всех страниц).
    /// 2026-11-19 (ответ Умара 19.11): строка партии {batch_id, product_id, name, remaining, expires_at, days_left, expired, received_at, lot_no}.</summary>
    internal static List<StockExpiringRow>? ParseExpiringRaw(JsonElement d, DateTime today)
    {
        if (d.ValueKind != JsonValueKind.Array
            && !(d.ValueKind == JsonValueKind.Object && new[] { "results", "items", "products", "expiring" }.Any(k => d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array)))
            return null;
        var rows = new List<StockExpiringRow>();
        foreach (var r in Rows(d, "expiring"))
        {
            var id = Str(r, "product_id") is { Length: > 0 } a ? a : Str(r, "id");
            var date = Date(r, "expires_at") ?? Date(r, "expiration_date") ?? Date(r, "expiry_date");
            if (id.Length == 0 || date is null)
                continue;
            var days = Num(r, "days_left") is { } dl ? (int)dl : (int)(date.Value.Date - today.Date).TotalDays;
            var expired = string.Equals(Str(r, "status"), "expired", StringComparison.OrdinalIgnoreCase) || days < 0
                || r.TryGetProperty("expired", out var ex) && ex.ValueKind == JsonValueKind.True;
            rows.Add(new StockExpiringRow(id, Str(r, "name") is { Length: > 0 } n ? n : Str(r, "product_name"), date.Value.Date, days, expired, Num(r, "remaining") ?? Num(r, "qty_left") ?? Num(r, "quantity") ?? Num(r, "qty") ?? 0,
                Str(r, "batch_id"), Str(r, "lot_no")));
        }
        return rows;
    }

    public static List<StockExpiringRow> GroupExpiring(List<StockExpiringRow> rows)
    {
        // Товар с несколькими партиями — одна запись с ближайшим сроком (так же, как справочник сроков ProductExpiryIndex).
        return rows.GroupBy(x => x.ProductId, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderBy(x => x.Date).First() with { Quantity = g.Sum(x => x.Quantity) }).ToList();
    }

    public static StockPolicies? ParsePolicies(JsonElement d)
    {
        if (d.ValueKind != JsonValueKind.Object)
            return null;
        var expired = Norm(Str(d, "expired_sale_policy"), StockPolicies.Allow, StockPolicies.Warn, StockPolicies.Block) ?? StockPolicies.Allow;
        var reserved = Norm(Str(d, "reserved_sale_policy"), StockPolicies.Warn, StockPolicies.Block) ?? StockPolicies.Warn;
        var batches = d.TryGetProperty("batches", out var b) && b.ValueKind == JsonValueKind.True;
        var shared = d.TryGetProperty("carcasses_shared", out var cs) && cs.ValueKind == JsonValueKind.True; // 2026-12-23 (выкатка 24.12): туши «общий вес»
        var salePin = d.TryGetProperty("negative_sale_pin", out var sp) && sp.ValueKind == JsonValueKind.True; // 2026-12-25 (#0019a): PIN на продажу в минус; нет поля — false
        return new StockPolicies(Str(d, "costing_method"), batches, expired, reserved, Str(d, "negative_stock_policy"), shared, salePin); // 2026-11-19 (ответ Умара 19.11): + negative_stock_policy
    }

    private static string? Norm(string value, params string[] allowed) =>
        allowed.FirstOrDefault(a => string.Equals(a, value.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>409 <c>insufficient_available</c> при резерве: свободного не хватило. available — сколько свободно (если сервер сообщил), иначе null.</summary>
    public static bool TryParseInsufficient(ApiException ex, out double? available)
    {
        available = null;
        if (ex.StatusCode != 409)
            return false;
        var raw = ex.Payload is { } p ? p.ToString() : "";
        if (!raw.Contains("insufficient_available", StringComparison.OrdinalIgnoreCase) && !ex.Message.Contains("insufficient_available", StringComparison.OrdinalIgnoreCase))
            return false;
        if (ex.Payload is { ValueKind: JsonValueKind.Object } o)
        {
            available = Num(o, "available");
            if (available is null && o.TryGetProperty("detail", out var det) && det.ValueKind == JsonValueKind.Object)
                available = Num(det, "available");
        }
        return true;
    }

    /// <summary>Поля строки прихода К-5: <c>expires_at</c> (или <c>produced_at</c> + <c>shelf_life_days</c>) и <c>lot_no</c>. Срок годности главнее: дата выпуска со сроком хранения не шлются вместе с ним.
    /// Без признака (<see cref="ExpiryFieldsOn"/>) тело прихода не меняется.</summary>
    public static void ApplyReceiptBatchFields(IDictionary<string, object?> item, DateTime? expiresAt, DateTime? producedAt, int? shelfLifeDays, string? lotNo, bool? enabled = null)
    {
        if (!(enabled ?? ExpiryFieldsOn))
            return;
        if (expiresAt is { } e)
            item["expires_at"] = e.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        else if (producedAt is { } p && shelfLifeDays is > 0)
        {
            item["produced_at"] = p.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            item["shelf_life_days"] = shelfLifeDays.Value;
        }
        if (!string.IsNullOrWhiteSpace(lotNo))
            item["lot_no"] = lotNo.Trim();
    }

    // ───────────── правила продажи (политики настроек склада) ─────────────

    /// <summary>Продажа из просроченной партии по политике сервера: allow — молчим, warn — «Продать всё равно / Отмена», block — только сообщение.</summary>
    public static StockSaleDecision ExpiredSale(string? policy, bool expired) =>
        !expired ? StockSaleDecision.Ok
        : string.Equals(policy, StockPolicies.Block, StringComparison.OrdinalIgnoreCase) ? StockSaleDecision.Block
        : string.Equals(policy, StockPolicies.Warn, StringComparison.OrdinalIgnoreCase) ? StockSaleDecision.Warn
        : StockSaleDecision.Ok;

    /// <summary>Продажа сверх свободного остатка: <paramref name="available"/> — свободно (null — сервер поле не отдал: проверки нет), <paramref name="wanted"/> — сколько в чеке вместе с добавляемым.</summary>
    public static StockSaleDecision OverAvailable(string? policy, double? available, double wanted) =>
        available is not { } free || wanted <= free + 0.0005 ? StockSaleDecision.Ok
        : string.Equals(policy, StockPolicies.Block, StringComparison.OrdinalIgnoreCase) ? StockSaleDecision.Block
        : StockSaleDecision.Warn;

    // ───────────── кеш настроек склада ─────────────

    private static StockPolicies? _policies;
    private static string _policiesAccount = "";
    private static DateTime _policiesAt = DateTime.MinValue;
    private static int _policiesBusy;
    // 2026-12-25 (аудит кассы №17, п. 1): для какого аккаунта уже пробовали взять настройки с диска (как ServerCapabilities._diskTriedFor).
    private static string? _policiesDiskTriedFor;
    // 2026-12-25 (аудит кассы №17, п. 4): settings/stock/ ответил 403 (роли кассира чтение закрыто) — для этого аккаунта настройка PIN считается известной:
    // последние сохранённые или «выключено», а не «неизвестно навсегда». Журнал — один раз на аккаунт.
    private static string? _policiesForbiddenFor;

    /// <summary>Настройки склада из памяти — только если у компании есть признак политики и настройки уже получены (иначе null = «как раньше»).</summary>
    public static StockPolicies? CachedPolicies
    {
        get
        {
            TryLoadPoliciesFromDisk(); // 2026-12-25 (аудит кассы №17, п. 1): после перезапуска без связи — последние известные настройки этого аккаунта
            return (ServerCapabilities.Has(ServerCapabilities.ExpiredSalePolicy) || ServerCapabilities.Has(ServerCapabilities.Reservations))
                   && _policiesAccount == ServerCapabilities.AccountKey() ? _policies : null;
        }
    }

    /// <summary>2026-12-23 (выкатка сервера 24.12): у компании включены туши «общий вес» (settings/stock/ carcasses_shared = true, настройки уже прочитаны для этого аккаунта).
    /// Не зависит от признаков политик: настройки читаются и при модуле туш (ServerCarcasses). Не прочитаны / старый сервер — false (как раньше).</summary>
    public static bool CarcassesSharedKnownOn => TryLoadPoliciesFromDisk() && _policiesAccount == ServerCapabilities.AccountKey() && _policies is { CarcassesShared: true };

    /// <summary>2026-12-25 (ответ бэкенда #0019a): магазин требует PIN владельца/админа на продажу кассиром в минус (settings/stock/ negative_sale_pin = true, настройки прочитаны
    /// для этого аккаунта). Как <see cref="CarcassesSharedKnownOn"/>: не зависит от признаков политик. Не прочитаны / старый сервер / поля нет — false (как раньше).</summary>
    public static bool NegativeSalePinKnownOn => TryLoadPoliciesFromDisk() && _policiesAccount == ServerCapabilities.AccountKey() && _policies is { NegativeSalePin: true };

    /// <summary>2026-12-25 (аудит кассы №16, п. 5): признак negative_sale_pin у сервера есть, а settings/stock/ для этого аккаунта ещё не прочитаны (запуск, смена аккаунта, сбой чтения) —
    /// неизвестно, требует ли магазин PIN. Признака нет — false (как раньше).</summary>
    // 2026-12-25 (аудит кассы №17, п. 1, 4): последние прочитанные настройки хранятся на диске по аккаунту — «неизвестно» только при самом первом запуске;
    // 403 на settings/stock/ — «известно» (сохранённые или выключено).
    public static bool NegativeSalePinUnknown =>
        TryLoadPoliciesFromDisk() && ServerCapabilities.Has(ServerCapabilities.NegativeSalePin)
        && !(_policiesAccount == ServerCapabilities.AccountKey() && _policies is not null)
        && _policiesForbiddenFor != ServerCapabilities.AccountKey();

    /// <summary>Запросить settings/stock/ в фоне (не чаще раза в 5 минут); сбой — прежние данные.</summary>
    public static void RefreshPoliciesInBackground()
    {
        if (DateTime.UtcNow - _policiesAt < TimeSpan.FromMinutes(5) && _policiesAccount == ServerCapabilities.AccountKey())
            return;
        if (Interlocked.Exchange(ref _policiesBusy, 1) == 1)
            return;
        Task.Run(async () =>
        {
            try { await RefreshPoliciesAsync().ConfigureAwait(false); }
            catch { /* журнал пишет RefreshPoliciesAsync */ }
            finally { Volatile.Write(ref _policiesBusy, 0); }
        }).FireAndForget("склад: фоновая задача"); // 2026-12-17: ошибка фона — в журнал
    }

    public static async Task<StockPolicies?> RefreshPoliciesAsync(CancellationToken ct = default)
    {
        var account = ServerCapabilities.AccountKey();
        _policiesAt = DateTime.UtcNow; // и неудача откладывает следующую попытку на 5 минут
        try
        {
            var p = ParsePolicies(await StockServerApi.SettingsAsync(null, ct).ConfigureAwait(false));
            _policies = p;
            _policiesAccount = account;
            if (p is not null)
                SavePoliciesToDisk(account, p); // 2026-12-25 (аудит кассы №17, п. 1): последние известные — на диск
            return p;
        }
        catch (ApiException ex) when (ex.StatusCode == 403)
        {
            // 2026-12-25 (аудит кассы №17, п. 4): роли кассира чтение настроек закрыто — не «неизвестно навсегда», а последние сохранённые (или выключено).
            TryLoadPoliciesFromDisk();
            if (_policiesForbiddenFor != account)
                PosLogger.Log("Склад: settings/stock/ — 403 (нет доступа у этой роли): PIN-настройка берётся последняя сохранённая"
                              + (_policiesAccount == account && _policies is not null ? "" : " (сохранённой нет — считается выключенной)") + ".", "WARNING");
            _policiesForbiddenFor = account;
            return _policiesAccount == account ? _policies : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TryLoadPoliciesFromDisk(); // 2026-12-25 (аудит кассы №17, п. 1)
            PosLogger.Log($"Склад: настройки settings/stock/ не получены ({ex.Message}) — политики не применяются.", "WARNING");
            return _policiesAccount == account ? _policies : null;
        }
    }

    /// <summary>2026-12-25 (аудит владельца №16, п. 3): настройки склада из ответа PATCH — сразу в память для текущего аккаунта.</summary>
    internal static void RememberPolicies(StockPolicies p)
    {
        _policies = p;
        _policiesAccount = ServerCapabilities.AccountKey();
        _policiesAt = DateTime.UtcNow;
        SavePoliciesToDisk(_policiesAccount, p); // 2026-12-25 (аудит кассы №17, п. 1)
    }

    /// <summary>Только для тестов: подставить настройки склада для текущего аккаунта (диск не трогается и не читается).</summary>
    internal static void SetPoliciesForTests(StockPolicies? p)
    {
        _policies = p;
        _policiesAccount = ServerCapabilities.AccountKey();
        _policiesAt = DateTime.UtcNow;
        _policiesDiskTriedFor = _policiesAccount;
        _policiesForbiddenFor = null;
    }

    /// <summary>2026-12-25 (аудит кассы №17): только для тестов — сбросить память настроек (файл на диске остаётся), как перезапуск кассы.</summary>
    internal static void ResetPoliciesMemoryForTests()
    {
        _policies = null;
        _policiesAccount = "";
        _policiesAt = DateTime.MinValue;
        _policiesDiskTriedFor = null;
        _policiesForbiddenFor = null;
    }

    // ───────────── 2026-12-25 (аудит кассы №17, п. 1): последние известные настройки склада — на диске, по аккаунту ─────────────
    // Раньше настройки жили только в памяти: после запуска без связи у магазина с выключенным PIN (признак negative_sale_pin сервер отдаёт всем) каждая продажа
    // сверх остатка считалась «PIN мог требоваться». Файл — рядом с server-capabilities.json (та же папка, тот же ключ «сервер + аккаунт|компания»), не больше 8 записей.

    private static string PoliciesFilePath => Path.Combine(ServerCapabilities.DirOverride ?? AppPaths.KassaLocal, "stock-policies.json");

    private static string PoliciesDiskKey(string account) => AppPaths.ServerKeyPrefix + account;

    /// <summary>Если в памяти настроек этого аккаунта нет — взять последние сохранённые (срок чтения не меняется: в фоне они всё равно запросятся заново). Всегда true (для выражений).</summary>
    private static bool TryLoadPoliciesFromDisk()
    {
        var account = ServerCapabilities.AccountKey();
        if (_policiesDiskTriedFor == account || account.Trim('|').Length == 0)
            return true;
        _policiesDiskTriedFor = account;
        if (_policiesAccount == account && _policies is not null)
            return true;
        try
        {
            var path = PoliciesFilePath;
            if (!File.Exists(path))
                return true;
            var text = AtomicFile.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text))
                return true;
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("accounts", out var accounts) && accounts.ValueKind == JsonValueKind.Object
                && accounts.TryGetProperty(PoliciesDiskKey(account), out var entry) && entry.ValueKind == JsonValueKind.Object
                && entry.TryGetProperty("settings", out var settings) && ParsePolicies(settings) is { } p)
            {
                _policies = p;
                _policiesAccount = account;
                PosLogger.Log($"Склад: взяты последние известные настройки settings/stock/ с диска (PIN на минус: {(p.NegativeSalePin ? "вкл" : "выкл")}), обновление запросится заново.", "INFO");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException)
        {
            PosLogger.Log($"Склад: файл последних настроек не прочитан ({ex.GetType().Name}).", "WARNING");
        }
        return true;
    }

    private static void SavePoliciesToDisk(string account, StockPolicies p)
    {
        if (account.Trim('|').Length == 0)
            return;
        try
        {
            var path = PoliciesFilePath;
            var accounts = new JsonObject();
            try
            {
                if (File.Exists(path) && AtomicFile.ReadAllText(path) is { Length: > 0 } old
                    && JsonNode.Parse(old) is JsonObject oldRoot && oldRoot["accounts"] is JsonObject oldAccounts)
                {
                    foreach (var kv in oldAccounts.ToArray())
                        if (accounts.Count < 7 && kv.Key != PoliciesDiskKey(account))
                            accounts[kv.Key] = kv.Value?.DeepClone();
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { /* битый файл — перепишем с нуля */ }
            // Форма — как ответ settings/stock/: при чтении разбирается тем же ParsePolicies.
            accounts[PoliciesDiskKey(account)] = new JsonObject
            {
                ["saved_at"] = DateTime.UtcNow.ToString("O"),
                ["settings"] = new JsonObject
                {
                    ["costing_method"] = p.CostingMethod,
                    ["batches"] = p.Batches,
                    ["expired_sale_policy"] = p.ExpiredSalePolicy,
                    ["reserved_sale_policy"] = p.ReservedSalePolicy,
                    ["negative_stock_policy"] = p.NegativeStockPolicy,
                    ["carcasses_shared"] = p.CarcassesShared,
                    ["negative_sale_pin"] = p.NegativeSalePin,
                },
            };
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.WriteAllText(path, new JsonObject { ["accounts"] = accounts }.ToJsonString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            PosLogger.Log($"Склад: последние настройки не записаны на диск ({ex.GetType().Name}).", "WARNING");
        }
    }

    // ───────────── резервы чека ─────────────

    /// <summary>Резервы, которые кассир продаёт этим чеком (id с сервера). Пусто — поле в чек не пишется.</summary>
    public static IReadOnlyList<string> ReservationIdsForSale { get; set; } = Array.Empty<string>();

    /// <summary>Дописывает <c>reservation_ids</c> в тело pos/checkout — только при признаке reservations и выбранном резерве. Уже заданное поле не трогает.</summary>
    public static void ApplyReservationIds(JsonObject body)
    {
        if (ReservationIdsForSale.Count == 0 || body["reservation_ids"] is not null || !ReservationsOn)
            return;
        var arr = new JsonArray();
        foreach (var id in ReservationIdsForSale)
            arr.Add(id);
        body["reservation_ids"] = arr;
    }

    // ───────────── подписи (5 языков) ─────────────

    public static string BatchState(StockBatch b, DateTime today) =>
        b.IsExpired(today) ? Tr.T("Просрочена", "Мөөнөтү өткөн", "Expired", "Süresi geçmiş", "Muddati o'tgan")
        : b.IsExpiring(today) ? Tr.T("Скоро истекает", "Жакында бүтөт", "Expires soon", "Yakında bitiyor", "Tez tugaydi")
        : "";

    public static string ExpiredSaleText(string title, DateTime date) =>
        Tr.T($"Товар «{title}» просрочен (срок до {date:dd.MM.yyyy}). Продать?", $"«{title}» товарынын мөөнөтү өткөн ({date:dd.MM.yyyy} чейин). Сатабызбы?",
            $"“{title}” is expired (best before {date:dd.MM.yyyy}). Sell it?", $"“{title}” ürününün süresi geçmiş (SKT {date:dd.MM.yyyy}). Satılsın mı?",
            $"“{title}” mahsulotining muddati o'tgan ({date:dd.MM.yyyy} gacha). Sotamizmi?");

    public static string ExpiredBlockedText(string title, DateTime date) =>
        Tr.T($"Товар «{title}» просрочен (срок до {date:dd.MM.yyyy}). Продажа запрещена настройками склада.", $"«{title}» товарынын мөөнөтү өткөн ({date:dd.MM.yyyy} чейин). Сатуу кампа жөндөөлөрү менен тыюу салынган.",
            $"“{title}” is expired (best before {date:dd.MM.yyyy}). Sale is blocked by the warehouse settings.", $"“{title}” ürününün süresi geçmiş (SKT {date:dd.MM.yyyy}). Satış depo ayarlarıyla engellendi.",
            $"“{title}” mahsulotining muddati o'tgan ({date:dd.MM.yyyy} gacha). Sotish ombor sozlamalari bilan taqiqlangan.");

    public static string OverAvailableText(string title, double free, double reserved) =>
        Tr.T($"Сверх свободного остатка: «{title}» — свободно {Q(free)}, в резерве {Q(reserved)}.", $"Бош калдыктан ашык: «{title}» — бош {Q(free)}, резервде {Q(reserved)}.",
            $"More than the free stock: “{title}” — free {Q(free)}, reserved {Q(reserved)}.", $"Serbest stoğun üstünde: “{title}” — serbest {Q(free)}, rezervde {Q(reserved)}.",
            $"Bo'sh qoldiqdan ortiq: “{title}” — bo'sh {Q(free)}, zaxirada {Q(reserved)}.");

    /// <summary>«Свободно 12 (в резерве 3)» — для таблицы товаров и карточки.</summary>
    public static string FreeText(double free, double reserved) =>
        Tr.T($"Свободно {Q(free)} (в резерве {Q(reserved)})", $"Бош {Q(free)} (резервде {Q(reserved)})", $"Free {Q(free)} (reserved {Q(reserved)})",
            $"Serbest {Q(free)} (rezervde {Q(reserved)})", $"Bo'sh {Q(free)} (zaxirada {Q(reserved)})");

    public static string Q(double v) => v.ToString("0.###", CultureInfo.CurrentCulture);

    // ───────────── JSON ─────────────

    private static IEnumerable<JsonElement> Rows(JsonElement d, string alt)
    {
        var arr = d;
        if (d.ValueKind == JsonValueKind.Object)
            foreach (var k in new[] { "results", alt, "items", "products" })
                if (d.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array)
                {
                    arr = v;
                    break;
                }
        if (arr.ValueKind == JsonValueKind.Array)
            foreach (var e in arr.EnumerateArray())
                if (e.ValueKind == JsonValueKind.Object)
                    yield return e;
    }

    internal static string Str(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString() ?? "", JsonValueKind.Number => v.GetRawText(), _ => "" }
            : "";

    internal static double? Num(JsonElement o, string name)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v))
            return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d))
            return d;
        return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : null;
    }

    /// <summary>2026-12-21 (аудит, деньги): число поля как decimal — для денег отчётов («0.1» и «0.2» дают ровно 0,3, большие суммы без потери копеек); число без поля или не число — null.
    /// Количества (штуки, кг) остаются в <see cref="Num"/>.</summary>
    internal static decimal? Dec(JsonElement o, string name)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v))
            return null;
        if (v.ValueKind == JsonValueKind.Number)
            return v.TryGetDecimal(out var d) ? d : double.IsFinite(v.GetDouble()) && Math.Abs(v.GetDouble()) < 7.9e27 ? (decimal)v.GetDouble() : null;
        return v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : null;
    }

    private static DateTime? Date(JsonElement o, string name) => ServerSerials.ParseDate(Str(o, name));

    /// <summary>Поле-справочник: строка или объект {name|full_name}.</summary>
    private static string Named(JsonElement o, string name)
    {
        if (o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object)
            return Str(v, "name") is { Length: > 0 } n ? n : Str(v, "full_name");
        return Str(o, name);
    }
}
