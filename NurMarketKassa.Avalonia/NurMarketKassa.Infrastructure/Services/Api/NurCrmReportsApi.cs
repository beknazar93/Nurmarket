using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Models;

namespace NurMarketKassa.Services.Api;

/// <summary>Новые адреса NurCRM, сделанные по ТЗ кассы (2026-09-28): отчёт смены (BE-10),
/// список возвратов (BE-09), поиск продажи по постоянному номеру (BE-08) и движения денег по
/// source_id (BE-06).
///
/// Отдельный файл, а не новые методы в ShiftApiService/SalesApiService: те правят и другие
/// доработки, а здесь только чтение. Транспорт тот же — NurMarketApiClient из DI (с защитой от
/// 429 и обновлением токена); его отдаёт <see cref="ClientResolver"/>, который приложение
/// задаёт при запуске (NurCrmReportsApiSetup в проекте кассы).
///
/// Все методы при любой ошибке сервера возвращают null (или пустой список) и пишут в журнал —
/// вызывающий код тогда считает по-старому (локальные счётчики, сводная аналитика).</summary>
public static class NurCrmReportsApi
{
    /// <summary>Откуда взять клиента API. null или исключение — «сервера нет», методы вернут null.</summary>
    public static Func<NurMarketApiClient?>? ClientResolver { get; set; }

    private static NurMarketApiClient? Client
    {
        get
        {
            try
            {
                var client = ClientResolver?.Invoke();
                return client is { AccessToken.Length: > 0 } ? client : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    // ── BE-10: отчёт смены ─────────────────────────────────────────────────────────────

    /// <summary>GET api/construction/shifts/{id}/report/ (~0,3 с). null — смена открыта без
    /// связи («offline-…»), сервер недоступен или ответил не отчётом.</summary>
    public static async Task<ServerShiftReport?> GetShiftReportAsync(string? shiftId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(shiftId) || !Guid.TryParse(shiftId.Trim(), out _) || Client is not { } client)
            return null;

        try
        {
            var data = await client.RequestAsync(
                HttpMethod.Get,
                $"api/construction/shifts/{Uri.EscapeDataString(shiftId.Trim())}/report/",
                null,
                null,
                ct).ConfigureAwait(false);
            return ServerShiftReport.TryParse(data);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Отчёт смены {shiftId} с сервера не получен: {ex.Message}", "SHIFTS");
            return null;
        }
    }

    // ── BE-09: возвраты ────────────────────────────────────────────────────────────────

    /// <summary>Строка списка возвратов сервера.</summary>
    public sealed record PosReturn(
        string Id,
        string? SaleId,
        long? SaleNumber,
        decimal Amount,
        bool IsFull,
        string? CashierId,
        string? ShiftId,
        DateTimeOffset? CreatedAt,
        // 2026-09-30: состав и причина — для вкладки «Возвраты» в «Финансах» (владелец: «частичный
        // возврат в аналитике не отображается»). У старых возвратов сервер отдаёт позиции без имени.
        string? ItemsText = null,
        decimal ItemsQty = 0m,
        string? Reason = null,
        // 2026-11-10 (правка и аннулирование возвратов 24 ч): version/status/can_edit/can_void по ответу сервера (нет полей — None, кнопок нет). Кнопки в окнах
        // «Возврат от клиента» — ReturnEditFlows.Bar / ShowCustomerReturnsAsync (2026-11-11).
        ReturnEditState? Edit = null,
        // 2026-11-11 (живой показ 1.17.85, Д-7: «Возврат №7328e9cf»): свой номер документа возврата, если сервер его присылает (number / doc_number / return_number).
        string? Number = null,
        // 2026-11-14 (П0-1): фискальные реквизиты возврата (fiscal_* ответа сервера); null — сервер полей не прислал (старый сервер).
        NurMarketKassa.Services.Fiscal.FiscalRequisites? Fiscal = null,
        // 2026-12-05 («По кассирам: 47e1e614-…»): имя кассира из ответа (cashier_name — сервер добавил 05.12) — первый источник имени; у ответов без поля имя
        // ищет StaffNames. CashierId остаётся номером (по нему отбираются возвраты смены).
        string? CashierName = null);

    /// <summary>GET api/main/pos/returns/?date_from&amp;date_to&amp;shift&amp;sale.
    ///
    /// Проверено 2026-09-28: date_to ВКЛЮЧАЕТ свой день (в отличие от списка продаж), сумма и
    /// число возвратов за день и за месяц совпадают с «Документы → Возврат продажи» сайта
    /// (21–28.09: 21 возврат, 21 973,00; 1–28.09: 22, 22 785,99). Ответ — простой массив.
    /// Пока у строк пустые items и shift=null (сервер не пишет смену возврата).
    /// null — сервер недоступен.</summary>
    public static async Task<IReadOnlyList<PosReturn>?> ListReturnsAsync(
        DateTime? dateFrom,
        DateTime? dateToInclusive,
        string? shiftId = null,
        string? saleId = null,
        CancellationToken ct = default,
        bool includeVoided = false)
    {
        if (Client is not { } client)
            return null;

        var query = new Dictionary<string, string>();
        // 2026-11-11 (сервер Умара): по умолчанию список БЕЗ аннулированных; status=all — со всеми (для плашки «АННУЛИРОВАН»). Итоги считать без IsVoided.
        if (includeVoided)
            query["status"] = "all";
        if (dateFrom is { } from)
            query["date_from"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (dateToInclusive is { } to)
            query["date_to"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(shiftId))
            query["shift"] = shiftId.Trim();
        if (!string.IsNullOrWhiteSpace(saleId))
            query["sale"] = saleId.Trim();

        try
        {
            var result = new List<PosReturn>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Сейчас сервер отдаёт массив целиком; если когда-нибудь станет страницами
            // ({count, next, results}) — дочитываем, но не бесконечно.
            for (var page = 1; page <= 20; page++)
            {
                if (page > 1)
                    query["page"] = page.ToString(CultureInfo.InvariantCulture);
                var data = await client.RequestAsync(HttpMethod.Get, "api/main/pos/returns/", null, query, ct).ConfigureAwait(false);
                var rows = data.ValueKind == JsonValueKind.Array
                    ? data
                    : data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array
                        ? r
                        : default;
                if (rows.ValueKind != JsonValueKind.Array)
                    break;

                var added = 0;
                foreach (var row in rows.EnumerateArray())
                {
                    var id = Str(row, "id");
                    if (id is null || !seen.Add(id))
                        continue;
                    added++;
                    StaffNames.Remember(Str(row, "cashier"), Str(row, "cashier_name") ?? Str(row, "cashier_display")); // 2026-12-05: пара «номер — имя» пригодится и другим экранам
                    var names = new List<string>();
                    var itemReasons = new List<string>();
                    var qty = 0m;
                    if (row.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var it in items.EnumerateArray())
                        {
                            var q = Dec(it, "qty") ?? 0m;
                            qty += q;
                            // 2026-11-01 (Ж-03): причина может лежать у позиции документа, а не в самом документе.
                            if (ReasonOf(it) is { Length: > 0 } itemReason && !itemReasons.Contains(itemReason))
                                itemReasons.Add(itemReason);
                            if (Str(it, "name") is { Length: > 0 } itemName)
                                names.Add(q > 0 && q != 1m ? $"{itemName} × {q:0.###}" : itemName);
                        }
                    }
                    result.Add(new PosReturn(
                        id,
                        Str(row, "sale"),
                        Long(row, "sale_number"),
                        Dec(row, "amount") ?? 0m,
                        row.TryGetProperty("is_full", out var full) && full.ValueKind == JsonValueKind.True,
                        Str(row, "cashier") ?? Str(row, "cashier_name") ?? Str(row, "cashier_display"), // 2026-12-05: сначала номер кассира, имя — отдельным полем CashierName
                        Str(row, "shift"),
                        Str(row, "created_at") is { } at
                            && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.None, out var created)
                            ? created
                            : null,
                        names.Count > 0 ? string.Join(", ", names) : null,
                        qty,
                        ReasonOf(row) ?? (itemReasons.Count > 0 ? string.Join("; ", itemReasons) : null),
                        ReturnEditState.Parse(row),
                        Str(row, "number") ?? Str(row, "doc_number") ?? Str(row, "return_number"),
                        row.TryGetProperty("fiscal_status", out _) ? NurMarketKassa.Services.Fiscal.FiscalRequisites.Parse(row) : null,
                        Str(row, "cashier_name") ?? Str(row, "cashier_display")));
                }

                var hasNext = data.ValueKind == JsonValueKind.Object
                              && data.TryGetProperty("next", out var next)
                              && next.ValueKind == JsonValueKind.String;
                if (!hasNext || added == 0)
                    break;
            }

            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Список возвратов с сервера не получен: {ex.Message}", "SALES");
            return null;
        }
    }

    /// <summary>2026-11-01 (Ж-03, живой прогон NBS): причина возврата у владельца везде «—», хотя кассир её вводил. Раньше читалось
    /// только поле <c>reason</c>; сервер может отдавать её под другим именем (касса шлёт и reason, и refund_reason) — берём первое
    /// непустое из известных имён.</summary>
    private static string? ReasonOf(JsonElement o)
    {
        // 2026-11-01 (приёмка): comment/note убраны — служебный комментарий документа не должен выдаваться за причину.
        foreach (var name in new[] { "reason", "refund_reason", "return_reason" })
            if (Str(o, name) is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text))
                return text.Trim();
        return null;
    }

    /// <summary>Число и сумма возвратов за дни [from; to] включительно — те же цифры, что
    /// «Документы → Возврат продажи» сайта. null — сервер недоступен.</summary>
    public static async Task<(int Count, decimal Sum)?> ReturnsTotalsAsync(DateTime from, DateTime toInclusive, CancellationToken ct = default)
    {
        var list = await ListReturnsAsync(from.Date, toInclusive.Date, ct: ct).ConfigureAwait(false);
        return list is null ? null : (list.Count(r => !IsVoided(r)), list.Where(r => !IsVoided(r)).Sum(r => r.Amount)); // 2026-11-11: аннулированные — не в итогах
    }

    /// <summary>2026-11-11: возврат аннулирован (status: voided) — в итоги не входит.</summary>
    public static bool IsVoided(PosReturn r) => r.Edit is { IsVoided: true };

    /// <summary>Возвраты одной смены. Сначала — по полю shift самого возврата (так будет, когда
    /// сервер начнёт его заполнять). ВРЕМЕННО (2026-09-28): shift у возвратов всегда пустой, поэтому
    /// отбираем по кассиру смены и времени: возврат сделан этим кассиром между открытием и закрытием
    /// смены (у кассира одновременно открыта только одна своя смена). null — сервер недоступен.</summary>
    public static async Task<(int Count, decimal Sum)?> ReturnsForShiftAsync(ServerShiftReport report, CancellationToken ct = default) =>
        await ReturnsListForShiftAsync(report, ct).ConfigureAwait(false) is { } chosen ? (chosen.Count, chosen.Sum(r => r.Amount)) : null;

    /// <summary>2026-12-05 (карточка смены, вкладка «Возвраты»): сами возвраты смены — тот же отбор, из которого считается <see cref="ReturnsForShiftAsync"/>,
    /// чтобы список и цифра плитки не расходились. null — сервер недоступен или в отчёте нет времени открытия.</summary>
    public static async Task<IReadOnlyList<PosReturn>?> ReturnsListForShiftAsync(ServerShiftReport report, CancellationToken ct = default)
    {
        if (report.OpenedAt is not { } opened || string.IsNullOrWhiteSpace(report.ShiftId))
            return null;

        var closed = report.ClosedAt ?? DateTimeOffset.Now;
        // Даты сервера — местные; берём с запасом в день с обеих сторон, точный отбор — по времени.
        var list = await ListReturnsAsync(
            opened.LocalDateTime.Date.AddDays(-1),
            closed.LocalDateTime.Date.AddDays(1),
            ct: ct).ConfigureAwait(false);
        return list is null ? null : PickShiftReturns(list, report, opened, closed);
    }

    /// <summary>Отбор возвратов одной смены из списка за её даты (без сети).</summary>
    public static IReadOnlyList<PosReturn> PickShiftReturns(IReadOnlyList<PosReturn> list, ServerShiftReport report, DateTimeOffset opened, DateTimeOffset closed)
    {
        var byShift = list.Where(r => string.Equals(r.ShiftId, report.ShiftId, StringComparison.OrdinalIgnoreCase)).ToList();
        var chosen = byShift.Count > 0 || list.Any(r => !string.IsNullOrEmpty(r.ShiftId))
            ? byShift
            : list.Where(r => r.CreatedAt is { } at
                              && at >= opened && at <= closed
                              && !string.IsNullOrEmpty(report.CashierId)
                              && string.Equals(r.CashierId, report.CashierId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        chosen.RemoveAll(IsVoided); // 2026-11-11: аннулированные — не в итогах смены
        return chosen;
    }

    // ── BE-08: постоянный номер чека ───────────────────────────────────────────────────

    /// <summary>Постоянный номер продажи (поле «number», присваивается сервером при оплате и
    /// больше не меняется). null — сервер его не прислал.</summary>
    public static long? TryReadSaleNumber(JsonElement sale) =>
        sale.ValueKind == JsonValueKind.Object ? Long(sale, "number") : null;

    /// <summary>Номер из того, что ввёл кассир: «1115», «№1115», «#001115». null — это не номер.</summary>
    public static long? ParseSaleNumber(string? text)
    {
        var t = (text ?? "").Trim().TrimStart('№', '#').Trim();
        return t.Length is > 0 and <= 12
               && t.All(char.IsAsciiDigit)
               && long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
               && n > 0
            ? n
            : null;
    }

    /// <summary>GET api/main/pos/sales/?number=N — продажа по постоянному номеру (строка списка
    /// продаж). Номер сверяется ещё раз: старый сервер параметр number проигнорировал бы и отдал
    /// первую страницу всех продаж. null — не найдено или сервер недоступен.</summary>
    public static async Task<JsonElement?> FindSaleByNumberAsync(long number, CancellationToken ct = default)
    {
        if (number <= 0 || Client is not { } client)
            return null;

        try
        {
            var data = await client.RequestAsync(
                HttpMethod.Get,
                "api/main/pos/sales/",
                null,
                new Dictionary<string, string> { ["number"] = number.ToString(CultureInfo.InvariantCulture) },
                ct).ConfigureAwait(false);
            var rows = data.ValueKind == JsonValueKind.Array
                ? data
                : data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var r) ? r : default;
            if (rows.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var row in rows.EnumerateArray())
            {
                if (TryReadSaleNumber(row) == number)
                    return row.Clone();
            }

            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Продажа №{number} не найдена на сервере: {ex.Message}", "SALES");
            return null;
        }
    }

    // ── BE-06: движения денег по source_id ─────────────────────────────────────────────

    /// <summary>GET api/construction/cashflows/?source_id=… — движения, записанные кассой под этим
    /// ID операции (внесение/изъятие). Фильтр сервер поддерживает с 2026-09-28; строки
    /// сверяются ещё раз на случай, если он его проигнорирует. null — сервер недоступен.</summary>
    public static async Task<IReadOnlyList<(string Id, string? SourceKind)>?> CashFlowsBySourceIdAsync(
        string sourceId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || Client is not { } client)
            return null;

        try
        {
            var data = await client.RequestAsync(
                HttpMethod.Get,
                "api/construction/cashflows/",
                null,
                new Dictionary<string, string> { ["source_id"] = sourceId.Trim() },
                ct).ConfigureAwait(false);
            var rows = data.ValueKind == JsonValueKind.Array
                ? data
                : data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var r) ? r : default;
            if (rows.ValueKind != JsonValueKind.Array)
                return null;

            var result = new List<(string, string?)>();
            foreach (var row in rows.EnumerateArray())
            {
                if (!string.Equals(Str(row, "source_id"), sourceId.Trim(), StringComparison.OrdinalIgnoreCase)
                    || Str(row, "id") is not { } id)
                    continue;
                result.Add((id, Str(row, "source_kind")));
            }

            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Движения денег по source_id не прочитаны: {ex.Message}", "SHIFT");
            return null;
        }
    }

    /// <summary>2026-10-04, стресс-тест на тестовом аккаунте: сколько денег сервер реально выдал по
    /// возврату — движения «pos_sale_return» этой продажи (source_id = id продажи), записанные в ту же
    /// секунду, что и документ возврата (±15 с по часам сервера); у смешанной оплаты их два — складываем.
    /// Сумма документа возврата бывает больше: у продажи «в долг» с предоплатой 10 из 34 документ — 34,
    /// а выдано наличными 10 (остаток долга просто списан). null — движений нет или сервер не ответил.</summary>
    public static async Task<decimal?> ReturnCashOutAsync(string? saleId, DateTimeOffset? returnCreatedAt, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(saleId) || returnCreatedAt is not { } docAt || Client is not { } client)
            return null;

        try
        {
            var data = await client.RequestAsync(
                HttpMethod.Get,
                "api/construction/cashflows/",
                null,
                new Dictionary<string, string> { ["source_kind"] = "pos_sale_return", ["source_id"] = saleId.Trim() },
                ct).ConfigureAwait(false);
            var rows = data.ValueKind == JsonValueKind.Array
                ? data
                : data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var r) ? r : default;
            if (rows.ValueKind != JsonValueKind.Array)
                return null;

            decimal? sum = null;
            foreach (var row in rows.EnumerateArray())
            {
                // Фильтры сервера сверяем ещё раз: старый сервер мог бы их проигнорировать.
                if (!string.Equals(Str(row, "source_id"), saleId.Trim(), StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(Str(row, "source_kind"), "pos_sale_return", StringComparison.OrdinalIgnoreCase)
                    || Str(row, "created_at") is not { } at
                    || !DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.None, out var flowAt)
                    || Math.Abs((flowAt - docAt).TotalSeconds) > 15
                    || Dec(row, "amount") is not { } amount)
                    continue;
                sum = (sum ?? 0m) + amount;
            }

            return sum;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Деньги по возврату продажи {saleId} не прочитаны: {ex.Message}", "SALES");
            return null;
        }
    }

    /// <summary>2026-11-27 (ответ Умара 27.11, dret2711; Д-2 жёсткого теста 26.11): сколько денег ФАКТИЧЕСКИ ушло из ящика по возврату этого чека — сумма расходов (type «expense»)
    /// из движений денег с source_id = id чека, записанных не раньше <paramref name="notBefore"/> (минута запаса на часы сервера) и относящихся к этой смене (если строка называет смену).
    /// Сервер до 27.11 писал расход только на предоплату (20 из 45, чек 2139), после исправления — предоплату вместе с чеком и отдельный расход «Возврат по чеку … (гашения долга)».
    /// Формат строки гашений (source_kind) не описан — берём все расходы этого чека. null — движения не прочитаны (поправку тогда не пишем).
    /// Чистая часть — <see cref="SumReturnDrawerExpenses"/> (тестируется без сети).</summary>
    public static async Task<decimal?> ReturnDrawerExpensesAsync(string? saleId, string? shiftId, DateTimeOffset? notBefore, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(saleId) || Client is not { } client)
            return null;
        try
        {
            var data = await client.RequestAsync(
                HttpMethod.Get,
                "api/construction/cashflows/",
                null,
                new Dictionary<string, string> { ["source_id"] = saleId.Trim() },
                ct).ConfigureAwait(false);
            var rows = data.ValueKind == JsonValueKind.Array
                ? data
                : data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var r) ? r : default;
            if (rows.ValueKind != JsonValueKind.Array)
                return null;
            return SumReturnDrawerExpenses(rows.EnumerateArray(), saleId, shiftId, notBefore);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Расходы ящика по возврату чека {saleId} не прочитаны: {ex.Message}", "SALES");
            return null;
        }
    }

    /// <summary>2026-11-27: сумма расходов ящика по чеку (см. <see cref="ReturnDrawerExpensesAsync"/>). Всегда число (0 — расходов нет).</summary>
    public static decimal SumReturnDrawerExpenses(IEnumerable<JsonElement> rows, string saleId, string? shiftId, DateTimeOffset? notBefore)
    {
        var sum = 0m;
        foreach (var row in rows)
        {
            if (!string.Equals(Str(row, "source_id"), saleId.Trim(), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Str(row, "type"), "expense", StringComparison.OrdinalIgnoreCase)
                || Dec(row, "amount") is not { } amount)
                continue;
            if (Str(row, "status") is { } status && string.Equals(status, "cancelled", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(shiftId) && Str(row, "shift") is { } rowShift
                && !string.Equals(rowShift, shiftId.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;
            if (notBefore is { } since)
            {
                if (Str(row, "created_at") is not { } at
                    || !DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.None, out var flowAt)
                    || flowAt < since - TimeSpan.FromMinutes(1))
                    continue;
            }
            sum += Math.Abs(amount);
        }
        return sum;
    }

    private static string? Str(JsonElement e, string key)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(key, out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(v.GetString()) ? null : v.GetString()!.Trim(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };
    }

    private static decimal? Dec(JsonElement e, string key) =>
        Str(e, key) is { } text && decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static long? Long(JsonElement e, string key) =>
        Str(e, key) is { } text && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
}
