using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Models;

namespace NurMarketKassa.Services;

/// <summary>Avalonia-host copy of shift history loading (uses AvaloniaHost.App statics).</summary>
public static class ShiftHistoryService
{
    /// <summary>Сколько годится уже скачанный полный список смен (см. <see cref="LoadAsync"/>).</summary>
    private static readonly TimeSpan RecentListMaxAge = TimeSpan.FromMinutes(5);

    /// <summary>2026-09-27, жалоба владельца «медленно открывает отчёты / Z-отчёт»: нажатие на
    /// смену в «Финансы → Смены» вызывает этот метод и ищет в ответе одну строку, а полный список
    /// сервер отдаёт 2,2–3,7 с — всё это время отчёт не открывался. Тот же список окно скачало
    /// секунды назад, поэтому без <paramref name="fresh"/> берём его снимок (не старше 5 минут,
    /// тот же вход); цифры в открытом отчёте затем сверяет с сервером сам ShiftDetailsDialog
    /// (одна смена, ~0,3 с). fresh=true — всегда с сервера, как раньше.</summary>
    public static async Task<IReadOnlyList<ShiftHistoryEntry>> LoadAsync(CancellationToken cancellationToken = default, bool fresh = false)
    {
        try
        {
            if (!fresh && NurMarketKassa.AvaloniaHost.App.ShiftApi.TryGetRecentShiftsList(RecentListMaxAge, out var recent))
                return await ParseNamedAsync(recent, cancellationToken).ConfigureAwait(false);

            var payload = await NurMarketKassa.AvaloniaHost.App.ShiftApi
                .ConstructionShiftsListAsync(ct: cancellationToken)
                .ConfigureAwait(false);
            LastLoadFailed = false;
            return await ParseNamedAsync(payload, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            LastLoadFailed = true;
            return Array.Empty<ShiftHistoryEntry>();
        }
    }

    /// <summary>2026-11-19 («Табель»: вся история смен не грузилась за 20 с): боевой «месячный» загрузчик — страницы списка с конца до начала нужного месяца,
    /// запоминает скачанное на 5 минут (привязан к входу). Исключение — ошибка страницы (её показывает окно).</summary>
    public static ShiftMonthLoader Month { get; } = new(
        async (page, ct) =>
        {
            var rows = await NurMarketKassa.AvaloniaHost.App.ShiftApi.ConstructionShiftsPageAsync(page, ct).ConfigureAwait(false);
            return rows is { } r ? await ParseNamedAsync(r, ct).ConfigureAwait(false) : null;
        },
        () => NurMarketKassa.AvaloniaHost.App.AuthApi?.AccessToken,
        // 2026-11-19 (ответ Умара: признак shifts_month_filter): есть признак — смены месяца одним запросом ?month=YYYY-MM&page_size=100; нет признака — перебор страниц выше.
        fetchMonthPage: async (year, month, page, ct) =>
        {
            var res = await NurMarketKassa.AvaloniaHost.App.ShiftApi.ConstructionShiftsMonthPageAsync(year, month, page, ct).ConfigureAwait(false);
            return res is { } p ? (await ParseNamedAsync(p.Rows, ct).ConfigureAwait(false), p.HasNext) : null;
        },
        monthFilterAvailable: MonthFilterAvailableAsync);

    /// <summary>2026-11-19: у сервера есть признак shifts_month_filter (запрос capabilities кэшируется на 10 минут; нет связи/входа — false, то есть прежний перебор страниц).</summary>
    private static async Task<bool> MonthFilterAvailableAsync(CancellationToken ct)
    {
        try
        {
            if (ServerLoyalty.ApiProvider?.Invoke() is not { } api || string.IsNullOrEmpty(api.AccessToken))
                return false;
            return await NurMarketKassa.Services.Api.ServerCapabilities.HasAsync(api, NurMarketKassa.Services.Api.ServerCapabilities.ShiftsMonthFilter, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>2026-10-31 (стресс-тест 1.17.68, п. 9): последняя загрузка списка смен с сервера не удалась — экран «Смены» говорит «Нет связи»,
    /// а не показывает пустой список без объяснения.</summary>
    public static bool LastLoadFailed { get; private set; }

    /// <summary>Одна смена с сервера — GET api/construction/shifts/{id}/ (0,2–0,5 с вместо 2–3 с
    /// у полного списка; поля те же). null — нет связи или смена не найдена.</summary>
    public static async Task<ShiftHistoryEntry?> LoadOneAsync(string? shiftId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(shiftId))
            return null;

        try
        {
            var payload = await NurMarketKassa.AvaloniaHost.App.ShiftApi
                .ConstructionShiftGetAsync(shiftId, cancellationToken)
                .ConfigureAwait(false);
            return (await ParseNamedAsync(payload, cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(s => string.Equals(s.ShiftNumber, shiftId, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException)
                PosLogger.Log($"Смена {shiftId} не прочитана с сервера: {ex.Message}", "SHIFTS");
            return null;
        }
    }

    /// <summary>2026-12-05: разбор + имена: если у смен остался неизвестный кассир (только служебный номер), один раз спрашиваем сервер и разбираем заново.</summary>
    private static async Task<IReadOnlyList<ShiftHistoryEntry>> ParseNamedAsync(JsonElement payload, CancellationToken ct)
    {
        var list = Parse(payload);
        var unnamed = list.Where(s => s.Cashier == StaffNames.Unknown).Select(s => (string?)s.CashierId).ToList();
        if (unnamed.Count == 0)
        {
            StaffNames.Save();
            return list;
        }
        await StaffNames.EnsureAsync(unnamed, ct).ConfigureAwait(false);
        return Parse(payload);
    }

    /// <summary>2026-12-05: имя кассира смены. Раньше при пустом cashier_display выводился номер из cashier / user_id.</summary>
    private static string CashierName(JsonElement row)
    {
        StaffNames.RememberFrom(row);
        foreach (var key in new[] { "cashier_display", "cashier", "cashier_name", "user_name" })
            if (StaffNames.Clean(TryString(row, key)) is { } name)
                return name;
        var shown = StaffNames.Display(TryString(row, "cashier", "cashier_id", "user_id"), null);
        return shown.Length > 0 ? shown : "—";
    }

    public static IReadOnlyList<ShiftHistoryEntry> Parse(JsonElement payload)
    {
        var list = new List<ShiftHistoryEntry>();
        foreach (var row in EnumerateRows(payload))
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            var id = TryString(row, "id", "shift_id", "uuid") ?? "";
            if (string.IsNullOrEmpty(id)) continue;
            var isOpen = TryBool(row, "is_open", "open") || string.Equals(TryString(row, "status"), "open", StringComparison.OrdinalIgnoreCase);
            list.Add(new ShiftHistoryEntry
            {
                ShiftNumber = id,
                OpenedAt = TryDate(row, "opened_at", "open_time", "started_at", "created_at"),
                ClosedAt = TryDate(row, "closed_at", "close_time", "ended_at", "finished_at"),
                // "cashier_display" — реальное имя ("Иван Иванов"), подтверждено рабочим кодом
                // в FinanceWindow.ParseShiftRow (тот же самый эндпоинт api/construction/shifts/).
                // Раньше здесь его не было вообще — на реальных данных "cashier"/"cashier_name"/
                // "user_name" в ответе сервера пусты, и в итоге показывался "user_id" (голый
                // GUID) — воспроизведено пользователем в StaffTimesheetWindow (2026-09-05), но
                // тот же баг был и в уже существующем окне "История смен" (тот же Parse).
                Cashier = CashierName(row),
                CashierId = TryString(row, "cashier", "cashier_id", "user_id") ?? "",
                // 2026-12-05 (карточка смены): касса смены — для сравнения с прошлой сменой этой кассы.
                CashboxId = TryString(row, "cashbox", "cashbox_id") ?? "",
                CashboxName = TryString(row, "cashbox_name", "cashbox_display") ?? "",
                Status = isOpen ? "Активна" : "Закрыта",
                // "sales_total" — та же история, что и с cashier_display: реальное поле выручки
                // в ответе сервера, подтверждено FinanceWindow.ParseShiftRow (2026-09-05,
                // воспроизведено пользователем — Табель показывал "0 сом" всем кассирам, хотя в
                // "Истории смен" по тем же сменам видна настоящая ненулевая выручка).
                Revenue = TryDecimal(row, "sales_total", "revenue", "total", "sum"),
                // Фактически пересчитанная кассиром сумма в ящике при закрытии смены.
                ClosingCash = TryNullableDecimal(row, "closing_cash", "closing_balance", "close_cash",
                    "cash_closing", "closing_amount", "actual_cash", "cash_at_close", "fact_cash"),
                // "opening_cash"/"start_cash" — те же имена полей, что ShiftBalanceHelper уже
                // проверил на реальном ответе этого же эндпоинта для текущей открытой смены.
                OpeningCash = TryNullableDecimal(row, "opening_cash", "start_cash"),
                // 2026-09-14: те же поля, что ShiftBalanceHelper.ReadShiftTotals уже проверил
                // для ТЕКУЩЕЙ открытой смены ("cash_sales_total"/"noncash_sales_total") и
                // FinanceWindow.ParseShiftRow — для "sales_count" (число чеков).
                CashSales = TryNullableDecimal(row, "cash_sales_total", "cash_sales"),
                NonCashSales = TryNullableDecimal(row, "noncash_sales_total", "non_cash_sales_total", "non_cash_sales"),
                DebtSales = TryNullableDecimal(row, "debt_sales_total", "debt_total", "debt"),
                SalesCount = TryNullableInt(row, "sales_count"),
                // Имена полей взяты не по аналогии, а из живого ответа сервера (2026-09-23):
                // income_total, expense_total, expected_cash, cash_diff.
                ExpenseTotal = TryNullableDecimal(row, "expense_total"),
                IncomeTotal = TryNullableDecimal(row, "income_total"),
                ExpectedCash = TryNullableDecimal(row, "expected_cash", "drawer_expected_cash", "ledger_expected_cash"),
                CashDiff = TryNullableDecimal(row, "cash_diff"),
            });
        }

        return list.OrderByDescending(s => s.OpenedAt ?? DateTime.MinValue).ToList();
    }

    private static IEnumerable<JsonElement> EnumerateRows(JsonElement payload)
    {
        if (payload.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in payload.EnumerateArray()) yield return el;
            yield break;
        }

        if (payload.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "data", "items", "results", "shifts" })
            {
                if (payload.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray()) yield return el;
                    yield break;
                }
            }

            // Ответ api/construction/shifts/{id}/ — сама смена, а не список.
            if (payload.TryGetProperty("id", out _))
                yield return payload;
        }
    }

    private static string? TryString(JsonElement row, params string[] names)
    {
        foreach (var n in names)
        {
            if (row.TryGetProperty(n, out var p))
            {
                if (p.ValueKind == JsonValueKind.String) return p.GetString();
                if (p.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                    return p.ToString();
            }
        }
        return null;
    }

    private static bool TryBool(JsonElement row, params string[] names)
    {
        foreach (var n in names)
        {
            if (row.TryGetProperty(n, out var p))
            {
                if (p.ValueKind == JsonValueKind.True) return true;
                if (p.ValueKind == JsonValueKind.False) return false;
                if (p.ValueKind == JsonValueKind.String && bool.TryParse(p.GetString(), out var b)) return b;
            }
        }
        return false;
    }

    private static DateTime? TryDate(JsonElement row, params string[] names)
    {
        foreach (var n in names)
        {
            if (!row.TryGetProperty(n, out var p)) continue;
            if (p.ValueKind == JsonValueKind.String && DateTime.TryParse(p.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) return dt; // 2026-11-05 (аудит №4, Л4-23): не по культуре ПК. 2026-11-06: В2 Л4-23 — RoundtripKind не нужен: со стилем None строка с «Z»/смещением и так переводится в местное время ПК (Kind=Local), как ждёт «Табель»; без смещения — Unspecified
        }
        return null;
    }

    private static decimal TryDecimal(JsonElement row, params string[] names)
    {
        foreach (var n in names)
        {
            if (!row.TryGetProperty(n, out var p)) continue;
            if (p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out var d)) return d;
            // Числа в JSON API всегда приходят с точкой — разбираем в инвариантной культуре.
            if (p.ValueKind == JsonValueKind.String &&
                decimal.TryParse(p.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d2)) return d2;
        }
        return 0;
    }

    private static int? TryNullableInt(JsonElement row, params string[] names)
    {
        foreach (var n in names)
        {
            if (!row.TryGetProperty(n, out var p)) continue;
            if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var i)) return i;
            if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out var i2)) return i2;
        }
        return null;
    }

    private static decimal? TryNullableDecimal(JsonElement row, params string[] names)
    {
        foreach (var n in names)
        {
            if (!row.TryGetProperty(n, out var p)) continue;
            if (p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out var d)) return d;
            if (p.ValueKind == JsonValueKind.String &&
                decimal.TryParse(p.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d2)) return d2;
        }
        return null;
    }
}
