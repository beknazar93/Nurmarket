using System.Text.Json;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-10-28, владелец: «Схема зарплат от чистой прибыли, от чистой маржи». Собирает данные для окна «Зарплата от прибыли»:
/// отчёт «Прибыль» (общая функция <see cref="ProfitReport"/> — те же цифры, что в «Прибыли и деньгах»), зарплата по схемам сервера
/// (analytics/market/?tab=salary — продажи и начислено по каждому сотруднику), часы по табелю (закрытые смены) и схемы «от прибыли»
/// (<see cref="ProfitPayStore"/>). Сам расчёт — чистый <see cref="ProfitPayCalculator"/>.</summary>
public sealed class ProfitPayData
{
    public DateTime From { get; init; }
    public DateTime To { get; init; }
    public ProfitReport.Snapshot? Snapshot { get; init; }
    public ProfitPayDocument Doc { get; set; } = new();
    public List<ServerRow> Server { get; init; } = new();
    public bool SalaryLoaded { get; init; }
    public Dictionary<string, decimal> Hours { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public bool HoursLoaded { get; init; }
    /// <summary>2026-11-06: В2 Л4-15 — сколько смен периода не вошло в часы как слишком длинные (забыли закрыть, &gt; 16 ч).</summary>
    public int SkippedLongShifts { get; init; }
    public ProfitPayResult? Result { get; private set; }
    /// <summary>2026-12-23 (аудит владельца №4, п. 5): отчёт пришёл, но себестоимость проданного неизвестна — расчёт заблокирован.</summary>
    public bool CogsUnknown => Snapshot is { CogsKnown: false };
    /// <summary>2026-12-23 (аудит владельца №6, п. 5): сервер не прислал ни расходов (opex), ни операционной прибыли, а есть схемы «от чистой прибыли» —
    /// чистая молча равнялась бы валовой и надбавки шли бы от завышенной прибыли; расчёт заблокирован с объяснением. Только схемы «от маржи» — считаются.</summary>
    public bool OpexUnknown => Snapshot is { CogsKnown: true, OpexKnown: false } && ProfitPayCalculator.UsesNetProfit(Doc.Shop, Doc.Schemes.Values);
    public List<ProfitPayExport.Row> Rows { get; private set; } = new();

    public sealed record ServerRow(string UserId, string Name, string SchemeLine, decimal Total, decimal Sales);

    /// <summary>Пересчёт по текущим схемам (после смены настроек или схемы данные с сервера заново не грузятся).</summary>
    public void Recompute()
    {
        // 2026-12-23 (аудит владельца №4, п. 5): себестоимость неизвестна — валовая была бы равна выручке; зарплату от прибыли не считаем (не платим с выручки)
        // 2026-12-23 (аудит владельца №7, п. 7): расходы неизвестны (OpexUnknown) — расчёт НЕ обнуляется целиком: схемы «от маржи» считаются, «от чистой» — «—» (как обещает текст окна)
        if (Snapshot is null || !Snapshot.CogsKnown)
        {
            Result = null;
            Rows = new();
            return;
        }
        var f = new ProfitPayFigures
        {
            Revenue = Snapshot.Revenue, Cogs = Snapshot.Cogs, Gross = Snapshot.Gross,
            ServerNet = Snapshot.Net, Returns = Snapshot.Returns ?? 0m, SupplierCash = Snapshot.SupplierCash ?? 0m,
            NetUnknown = !Snapshot.OpexKnown,
        };
        foreach (var l in Snapshot.Lines)
            f.Expenses[l.Key] = l.Amount; // 2026-12-23 (аудит владельца №7, п. 7): ExpenseLine.Amount — decimal
        var emps = new List<ProfitPayEmployee>();
        foreach (var r in Server)
            emps.Add(new ProfitPayEmployee
            {
                UserId = r.UserId, Name = r.Name, Sales = r.Sales,
                Hours = HoursFor(r.UserId, r.Name),
            });
        foreach (var s in Doc.Schemes.Values.Where(s => emps.All(e => !string.Equals(e.UserId, s.UserId, StringComparison.OrdinalIgnoreCase))))
            emps.Add(new ProfitPayEmployee
            {
                UserId = s.UserId, Name = s.Name, Sales = 0,
                Hours = HoursFor(s.UserId, s.Name),
            });
        // 2026-12-23 (аудит владельца №6, п. 9): «Вычесть возвраты отдельно» из старых настроек не применяется — выручка pnl уже за вычетом возвратов (#0018a), был бы двойной вычет
        var shop = Doc.Shop.Clone();
        shop.SubtractReturns = false;
        Result = ProfitPayCalculator.Compute(shop, Doc.Schemes.Values.ToList(), f, emps);
        if (SkippedLongShifts > 0)
            Result.ShopSteps.Add(Tr.T($"Смен длиннее {ProfitPayCalculator.MaxShiftHours:0} ч в часы не взято: {SkippedLongShifts} (похоже, смену забыли закрыть — проверьте в «Табеле»).",
                $"{ProfitPayCalculator.MaxShiftHours:0} сааттан узун смендер саатка кирген жок: {SkippedLongShifts} (смена жабылбай калган окшойт — «Табелден» текшериңиз).",
                $"Shifts longer than {ProfitPayCalculator.MaxShiftHours:0} h are not counted in hours: {SkippedLongShifts} (the shift was probably left open — check the Timesheet).",
                $"{ProfitPayCalculator.MaxShiftHours:0} saatten uzun vardiyalar saate eklenmedi: {SkippedLongShifts} (vardiya açık kalmış olabilir — Puantaj'ı kontrol edin).",
                $"{ProfitPayCalculator.MaxShiftHours:0} soatdan uzun smenalar soatga qo'shilmadi: {SkippedLongShifts} (smena yopilmay qolgan ko'rinadi — «Tabel»ni tekshiring)."));

        Rows = new();
        foreach (var e in emps.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var server = Server.FirstOrDefault(x => string.Equals(x.UserId, e.UserId, StringComparison.OrdinalIgnoreCase));
            var line = Result.Lines.FirstOrDefault(l => string.Equals(l.UserId, e.UserId, StringComparison.OrdinalIgnoreCase));
            Doc.Schemes.TryGetValue(e.UserId, out var scheme);
            if (line is null && server is null)
                continue;
            var schemeText = server?.SchemeLine ?? "";
            if (scheme is { Active: true })
                schemeText = (schemeText.Length > 0 ? schemeText + " + " : "") + Describe(scheme, Doc.Shop);
            Rows.Add(new ProfitPayExport.Row(e.UserId, e.Name, schemeText, server?.Total ?? 0m, line?.Amount ?? 0m, line?.Note ?? "", line?.Steps ?? new List<string>(), line?.Unknown ?? false));
        }
    }

    /// <summary>2026-11-06: В2 Л4-15 — часы сотрудника: сначала по id (user_id сервера = id кассира смены, как в «Табеле»), потом по имени.</summary>
    private decimal? HoursFor(string userId, string name) =>
        !string.IsNullOrWhiteSpace(userId) && Hours.TryGetValue(ProfitPayCalculator.IdKey(userId), out var byId) ? byId
        : Hours.TryGetValue(ProfitPayCalculator.NameKey(name), out var byName) ? byName
        : null;

    /// <summary>2026-11-06: В2 Н1-04 — в тексте теперь и «от» (раньше пустые переводы ky/tr/uz в отдельном Tr.T); падеж ky/tr/uz уже в слове.</summary>
    public static string BaseTitle(ProfitPayBase b) => b switch
    {
        ProfitPayBase.Margin => Tr.T("от чистой маржи", "таза маржадан", "of net margin", "net marjdan", "sof marjadan"),
        ProfitPayBase.NetProfit => Tr.T("от чистой прибыли", "таза пайдадан", "of net profit", "net kârdan", "sof foydadan"),
        _ => "",
    };

    /// <summary>«5 % от чистой маржи (по своим продажам)».</summary>
    public static string Describe(ProfitPayScheme s, ProfitPayShopSettings shop)
    {
        var rule = s.Scope == ProfitPayScope.Pool ? shop.Pool : s.Rule;
        var pct = rule.Progressive
            ? $"{rule.Percent:0.##} % / {rule.PercentAbove:0.##} %"
            : $"{rule.Percent:0.##} %";
        var scope = s.Scope switch
        {
            ProfitPayScope.Own => Tr.T("по своим продажам", "өз сатуулары боюнча", "by own sales", "kendi satışlarına göre", "o'z sotuvlari bo'yicha"),
            ProfitPayScope.Shop => Tr.T("по результату магазина", "дүкөндүн жыйынтыгы боюнча", "by shop result", "mağaza sonucuna göre", "do'kon natijasi bo'yicha"),
            _ => Tr.T("общий пул", "жалпы пул", "shared pool", "ortak havuz", "umumiy pul"),
        };
        return pct + " " + BaseTitle(rule.Base) + " (" + scope + ")";
    }

    public static async Task<ProfitPayData> LoadAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var api = App.GetRequiredService<NurMarketApiClient>();
        var docTask = ProfitPayStore.LoadAsync(ct);
        var snapTask = ProfitReport.FetchAsync(api, from, to, wantSupplierCash: true, wantReturns: true, ct);
        var salaryTask = App.SalesApi.MarketSalaryReportAsync(from, to, ct);
        var shiftsTask = ShiftHistoryService.LoadAsync(ct, fresh: false);
        var doc = await docTask.ConfigureAwait(true);
        var snap = await snapTask.ConfigureAwait(true);

        var server = new List<ServerRow>();
        var salaryOk = false;
        try
        {
            var data = await salaryTask.ConfigureAwait(true);
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
            {
                salaryOk = true;
                foreach (var r in rows.EnumerateArray())
                {
                    var id = SalaryWindow.Str(r, "user_id");
                    if (id.Length == 0)
                        continue;
                    var row = SalaryWindow.SalaryRow.From(r);
                    // Продажи сотрудника — как кассира (каждый чек у одного кассира, сумма по всем ≤ выручки магазина).
                    // 2026-12-23 (аудит владельца №7, п. 7): суммы — decimal из текста числа (было double → копейки в доле продаж и начислении)
                    var sales = (r.TryGetProperty("cashier_sales_period", out _) ? OwnerJsonMoney.NumOrNull(r, "cashier_sales_period") : OwnerJsonMoney.NumOrNull(r, "employee_sales_period")) ?? 0m;
                    server.Add(new ServerRow(id, row.Name, row.SchemeLine, OwnerJsonMoney.NumOrNull(r, "total") ?? 0m, sales));
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Зарплата от прибыли: зарплата по схемам сервера не получена: {ex.Message}", "WARNING");
        }

        var shifts = await shiftsTask.ConfigureAwait(true);
        var hours = ProfitPayCalculator.HoursInPeriod(shifts, from, to, out var skippedLong);
        var result = new ProfitPayData { From = from, To = to, Snapshot = snap, Doc = doc, Server = server, SalaryLoaded = salaryOk, Hours = hours, HoursLoaded = shifts.Count > 0, SkippedLongShifts = skippedLong };
        result.Recompute();
        return result;
    }
}
