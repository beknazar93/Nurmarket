using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Models;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-05 (карточка смены «всё в одном окне», идея из UMAG): отбор и раскладка данных вкладок окна смены — без сети и окон.
/// Деньги здесь не пересчитываются по-своему: те же статусы выручки (<see cref="ShiftProductsSummary.IsRevenueStatus"/>), то же правило долгового чека,
/// что у плитки «Долг», строки раскладки ящика — как их прислал сервер. Чего не хватает до итога — отдельной строкой «не объяснено», а не подгонкой.</summary>
public static class ShiftCardData
{
    // ── Продажи по часам ───────────────────────────────────────────────────────────

    /// <param name="OnCredit">Чек «в долг» (<see cref="IsCreditReceipt"/>), в том числе уже погашенный.</param>
    /// <param name="PaidAtSale">Для чека «в долг»: внесено при самой продаже (cash_received деталей чека); null — неизвестно.</param>
    public sealed record SalePoint(DateTime LocalAt, string Status, double Total, bool OnCredit = false, double? PaidAtSale = null);

    public sealed record HourBucket(DateTime Start, int Count, double Total);

    /// <summary>Дольше стольких часов (смену не закрывали несколькими днями) пустые часы не показываем — только часы с продажами.</summary>
    public const int MaxContinuousHours = 36;

    /// <summary>2026-12-05: чек «в долг» — по способу оплаты или статусу: после погашения статус становится paid, а способ остаётся debt.</summary>
    public static bool IsCreditReceipt(string? status, string? paymentMethod) => status == "debt" || paymentMethod == "debt";

    /// <summary>2026-12-05 (живая проверка: «Прочее / не объяснено −388,00»): сколько чека входит в график — то же, что в выручку смены без долга. Обычный чек выручки —
    /// целиком; из чека «в долг», хоть и погашенного, — только внесённое при продаже. null — чек в график не входит.</summary>
    public static double? RevenuePart(SalePoint sale)
    {
        var revenueStatus = ShiftProductsSummary.IsRevenueStatus(sale.Status);
        if (!sale.OnCredit)
            return revenueStatus ? sale.Total : null;
        if (!revenueStatus && sale.Status != "debt")
            return null;
        var paid = Math.Clamp(sale.PaidAtSale ?? 0, 0, Math.Max(0, sale.Total));
        return paid > 0.005 ? paid : null;
    }

    /// <param name="Difference">Выручка смены без долга минус итог по часам.</param>
    /// <param name="PrepaidOutside">Предоплата долга из отчёта смены, которой нет в графике.</param>
    public sealed record HourlyGap(decimal Difference, decimal PrepaidOutside, decimal Unexplained);

    /// <summary>null — график сходится с выручкой смены.</summary>
    public static HourlyGap? ExplainHourly(decimal revenueNoDebt, decimal hoursTotal, decimal serverPrepaid, decimal prepaidInHours)
    {
        var difference = revenueNoDebt - hoursTotal;
        if (Math.Abs(difference) < 0.01m)
            return null;
        var outside = Math.Max(0m, serverPrepaid - prepaidInHours);
        return new HourlyGap(difference, outside, difference - outside);
    }

    /// <summary>Чеки выручки смены по часам местного времени, по возрастанию; сумма чека — <see cref="RevenuePart"/>. Пустые часы между открытием и последним чеком
    /// (или закрытием) входят с нулём — провалы видны. Отменённые чеки и долговая часть сюда не входят.</summary>
    public static IReadOnlyList<HourBucket> SalesByHour(IEnumerable<SalePoint> sales, DateTime? openedLocal, DateTime? closedLocal)
    {
        var picked = sales.Where(s => s.LocalAt != default && RevenuePart(s) is not null).ToList();
        if (picked.Count == 0)
            return [];

        var byHour = picked.GroupBy(s => HourOf(s.LocalAt))
            .ToDictionary(g => g.Key, g => new HourBucket(g.Key, g.Count(), Math.Round(g.Sum(s => RevenuePart(s)!.Value), 2)));
        var first = byHour.Keys.Min();
        var last = byHour.Keys.Max();
        if (openedLocal is { } opened && HourOf(opened) < first)
            first = HourOf(opened);
        if (closedLocal is { } closed && HourOf(closed) > last)
            last = HourOf(closed);
        if ((last - first).TotalHours >= MaxContinuousHours)
            return byHour.Values.OrderBy(b => b.Start).ToList();

        var result = new List<HourBucket>();
        for (var hour = first; hour <= last; hour = hour.AddHours(1))
            result.Add(byHour.TryGetValue(hour, out var bucket) ? bucket : new HourBucket(hour, 0, 0));
        return result;
    }

    private static DateTime HourOf(DateTime at) => new(at.Year, at.Month, at.Day, at.Hour, 0, 0, at.Kind);

    // ── Долговые чеки ──────────────────────────────────────────────────────────────

    /// <summary>Чек «в долг» — то же правило, что у расшифровки плитки «Долг».</summary>
    public static bool IsDebtSale(string? status, string? paymentMethod, double debt) =>
        status == "debt" || paymentMethod == "debt" || debt > 0.005;

    public static bool IsCanceled(string? status) =>
        string.Equals(status, "canceled", StringComparison.OrdinalIgnoreCase) || string.Equals(status, "cancelled", StringComparison.OrdinalIgnoreCase);

    // ── Прошлая смена для сравнения ────────────────────────────────────────────────

    public enum PreviousBasis { None, Cashbox, Cashier }

    /// <summary>Ближайшая ЗАКРЫТАЯ смена, открытая раньше этой: той же кассы (cashbox); если касса неизвестна (null) — того же кассира.
    /// Касса известна, но подходящей смены в списке нет — null (вызывающий догружает список дальше или повторяет без кассы).</summary>
    public static (ShiftHistoryEntry? Shift, PreviousBasis Basis) FindPrevious(IEnumerable<ShiftHistoryEntry> shifts, string shiftId, DateTime? openedAt,
        string? cashboxId, string? cashierId)
    {
        if (openedAt is not { } opened)
            return (null, PreviousBasis.None);
        var byCashbox = !string.IsNullOrWhiteSpace(cashboxId);
        if (!byCashbox && string.IsNullOrWhiteSpace(cashierId))
            return (null, PreviousBasis.None);

        var found = shifts
            .Where(s => !string.Equals(s.ShiftNumber, shiftId, StringComparison.OrdinalIgnoreCase)
                        && s.ClosedAt is not null
                        && s.OpenedAt is { } at && at < opened
                        && (byCashbox
                            ? string.Equals(s.CashboxId, cashboxId, StringComparison.OrdinalIgnoreCase)
                            : string.Equals(s.CashierId, cashierId, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(s => s.OpenedAt)
            .FirstOrDefault();
        return found is null ? (null, PreviousBasis.None) : (found, byCashbox ? PreviousBasis.Cashbox : PreviousBasis.Cashier);
    }

    // ── Сравнение с прошлой сменой ─────────────────────────────────────────────────

    /// <summary>2026-12-05: расчёт вынесен из окна смены (проверка check-money-in-views), правило то же: на сколько процентов изменилась сумма —
    /// без знака, целыми, половина от нуля. null — прошлой суммы нет (ноль или меньше) или изменения нет: процент не показывается.</summary>
    public static decimal? ChangePercent(decimal before, decimal delta) =>
        before > 0m && delta != 0m ? Math.Round(Math.Abs(delta / before * 100m), MidpointRounding.AwayFromZero) : null;

    // ── Приходы (закупы) смены ─────────────────────────────────────────────────────

    /// <param name="Bound">Приходы, у которых сервер указал эту смену.</param>
    /// <param name="ByTime">Приходы без смены, оформленные между открытием и закрытием смены (вся компания).</param>
    public sealed record ShiftPurchases(IReadOnlyList<SupplierReceipt> Bound, IReadOnlyList<SupplierReceipt> ByTime);

    /// <summary>Приходы с другой сменой в обеих выборках отсутствуют.</summary>
    public static ShiftPurchases SplitPurchases(IEnumerable<SupplierReceipt> receipts, string shiftId, DateTime? openedLocal, DateTime? closedLocal, DateTime nowLocal)
    {
        var bound = new List<SupplierReceipt>();
        var byTime = new List<SupplierReceipt>();
        foreach (var r in receipts)
        {
            if (r.ShiftId.Length > 0)
            {
                if (string.Equals(r.ShiftId, shiftId, StringComparison.OrdinalIgnoreCase))
                    bound.Add(r);
                continue;
            }
            if (openedLocal is { } from && r.CreatedAt is { } at && at >= from && at <= (closedLocal ?? nowLocal))
                byTime.Add(r);
        }
        return new ShiftPurchases(bound.OrderBy(r => r.CreatedAt).ToList(), byTime.OrderBy(r => r.CreatedAt).ToList());
    }

    // ── Убрано из чека (журнал этой кассы) ─────────────────────────────────────────

    /// <summary>Записи журнала «Удалено из чека» этой смены и этой компании (правило компании — как в окне «Удалено из чека»), по времени.</summary>
    public static IReadOnlyList<CartRemovalRecord> RemovalsForShift(IEnumerable<CartRemovalRecord> all, string shiftId, string? companyId) =>
        all.Where(r => string.Equals(r.ShiftId, shiftId, StringComparison.OrdinalIgnoreCase)
                       && (string.IsNullOrWhiteSpace(r.CompanyId)
                           || (!string.IsNullOrWhiteSpace(companyId) && string.Equals(r.CompanyId, companyId, StringComparison.OrdinalIgnoreCase))))
            .OrderBy(r => r.At)
            .ToList();

    // ── Журнал удалений сервера (вся компания) ─────────────────────────────────────

    public sealed record ServerDeletion(DateTime At, string Product, double Quantity, string Who);

    /// <param name="OutOfReach">Сервер отдал только последние записи, и все они новее смены — данных за смену нет.</param>
    /// <param name="Partial">Страница заполнена и не доходит до открытия смены — записи за смену могут быть неполными.</param>
    public sealed record DeletionJournal(IReadOnlyList<ServerDeletion> Items, bool OutOfReach, bool Partial);

    /// <summary>Записи GET api/main/pos/cart-item-deletions/ между открытием и закрытием смены. Смены и суммы в записях нет.</summary>
    public static DeletionJournal DeletionsForShift(IReadOnlyList<JsonElement> rows, DateTime? openedLocal, DateTime? closedLocal, DateTime nowLocal, int pageSize)
    {
        if (openedLocal is not { } from)
            return new DeletionJournal([], OutOfReach: true, Partial: false);
        var to = closedLocal ?? nowLocal;
        var parsed = new List<ServerDeletion>();
        foreach (var row in rows)
        {
            if (row.ValueKind != JsonValueKind.Object || !DateTimeOffset.TryParse(Str(row, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                continue;
            var quantityText = row.TryGetProperty("quantity", out var q)
                ? q.ValueKind == JsonValueKind.Number ? q.GetRawText() : q.ValueKind == JsonValueKind.String ? q.GetString() : null
                : null;
            double.TryParse(quantityText, NumberStyles.Number, CultureInfo.InvariantCulture, out var quantity);
            parsed.Add(new ServerDeletion(at.LocalDateTime, Str(row, "product_name") ?? "—", quantity, Str(row, "deleted_by_display") ?? ""));
        }
        var full = rows.Count >= pageSize && parsed.Count > 0;
        var oldest = full ? parsed.Min(p => p.At) : default;
        var outOfReach = full && oldest > to;
        return new DeletionJournal(parsed.Where(p => p.At >= from && p.At <= to).OrderBy(p => p.At).ToList(), outOfReach, !outOfReach && full && oldest > from);
    }

    // ── Движения ящика смены (сервер) ──────────────────────────────────────────────

    public sealed record DrawerFlow(DateTime? At, bool IsDeposit, double Amount, string Title, string Cashier);

    /// <summary>Внесения и изъятия ящика смены из строк GET api/construction/cashflows/?shift=… Вид, смена и статус проверяются ещё раз (сервер может проигнорировать
    /// фильтр); отклонённые и отменённые не считаются.</summary>
    public static IReadOnlyList<DrawerFlow> ParseDrawerFlows(IEnumerable<JsonElement> rows, string shiftId)
    {
        var result = new List<DrawerFlow>();
        foreach (var row in rows)
        {
            if (row.ValueKind != JsonValueKind.Object)
                continue;
            var kind = Str(row, "source_kind");
            var isDeposit = string.Equals(kind, "shift_drawer_inflow", StringComparison.OrdinalIgnoreCase);
            if (!isDeposit && !string.Equals(kind, "shift_drawer_outflow", StringComparison.OrdinalIgnoreCase))
                continue;
            if (Str(row, "status") is "rejected" or "cancelled")
                continue;
            if (Str(row, "shift") is { Length: > 0 } rowShift && !string.Equals(rowShift, shiftId, StringComparison.OrdinalIgnoreCase))
                continue;
            var amountText = row.TryGetProperty("amount", out var a)
                ? a.ValueKind == JsonValueKind.Number ? a.GetRawText() : a.ValueKind == JsonValueKind.String ? a.GetString() : null
                : null;
            if (!double.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
                continue;
            var name = Str(row, "name");
            var category = Str(row, "category_title");
            var article = isDeposit ? CashArticles.FromDepositFlow(name, category) : CashArticles.FromFlow(name, category);
            var title = article is null ? name ?? "" : article.Names.Length >= 5 ? article.Title : article.Ru;
            DateTime? at = DateTimeOffset.TryParse(Str(row, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed.LocalDateTime : null;
            result.Add(new DrawerFlow(at, isDeposit, amount, title, Str(row, "cashier_display") ?? ""));
        }
        return result.OrderBy(f => f.At).ToList();
    }

    /// <summary>Все движения ящика смены с сервера (только чтение). null — входа нет.</summary>
    public static async Task<IReadOnlyList<DrawerFlow>?> LoadDrawerFlowsAsync(string shiftId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(shiftId) || NurCrmReportsApi.ClientResolver?.Invoke() is not { AccessToken.Length: > 0 } api)
            return null;
        var result = new List<DrawerFlow>();
        foreach (var kind in new[] { "shift_drawer_inflow", "shift_drawer_outflow" })
        {
            for (var page = 1; page <= 10; page++)
            {
                var data = await api.RequestAsync(HttpMethod.Get, "api/construction/cashflows/", null,
                    new Dictionary<string, string>
                    {
                        ["shift"] = shiftId,
                        ["source_kind"] = kind,
                        ["page_size"] = "500",
                        ["page"] = page.ToString(CultureInfo.InvariantCulture),
                    }, ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                // Сервер мог проигнорировать фильтр вида — чужой вид отсеиваем, чтобы два прохода не задвоили строки.
                result.AddRange(ParseDrawerFlows(NurMarketApiClient.UnwrapList(data), shiftId).Where(f => f.IsDeposit == (kind == "shift_drawer_inflow")));
                if (!(data.ValueKind == JsonValueKind.Object && data.TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.String))
                    break;
            }
        }
        return result.OrderBy(f => f.At).ToList();
    }

    // ── Раскладка ящика по данным сервера (cash_in_drawer_breakdown) ────────────────

    /// <summary>Итоговая строка раскладки сервера — не слагаемое.</summary>
    private const string ExpectedRowCode = "expected_cash";

    /// <param name="Rows">Ненулевые слагаемые сервера (начальная сумма — всегда), суммы со знаком.</param>
    /// <param name="Unexplained">expected_cash минус сумма слагаемых; 0 — раскладка сходится.</param>
    /// <param name="TillFix">Поправка кассы к ожидаемой сумме сервера (<see cref="ShiftExpectedCash"/>) — на столько «В ящике должно быть» окна отличается от суммы сервера.</param>
    public sealed record ServerDrawer(IReadOnlyList<(string Code, decimal Amount)> Rows, decimal Unexplained, decimal ServerExpected, decimal TillFix);

    /// <summary>null — сервер раскладку или ожидаемую сумму не прислал.</summary>
    public static ServerDrawer? BuildServerDrawer(ServerShiftReport? report, string shiftId)
    {
        if (report?.ExpectedCash is not { } expected || report.DrawerBreakdown.Count == 0)
            return null;
        var terms = report.DrawerBreakdown.Where(r => !string.Equals(r.Code, ExpectedRowCode, StringComparison.OrdinalIgnoreCase)).ToList();
        var unexplained = expected - terms.Sum(r => r.Amount);
        if (Math.Abs(unexplained) < 0.01m)
            unexplained = 0m;
        var shown = terms.Where(r => r.Amount != 0m || string.Equals(r.Code, "opening", StringComparison.OrdinalIgnoreCase)).ToList();
        return new ServerDrawer(shown, unexplained, expected, ShiftExpectedCash.Correction(shiftId));
    }

    /// <summary>Название слагаемого раскладки сервера; незнакомый код не прячется — «Другое (код)».</summary>
    public static string DrawerRowTitle(string code) => code.ToLowerInvariant() switch
    {
        "opening" => Tr.T("Начальная сумма", "Баштапкы сумма", "Opening amount", "Başlangıç tutarı", "Boshlang'ich summa"),
        "cash_sales_excl_prepayments" => Tr.T("Наличные продажи (без предоплаты долга)", "Накталай сатуулар (карыздын алдын ала төлөмүсүз)", "Cash sales (without debt prepayments)",
            "Nakit satışlar (borç ön ödemesi hariç)", "Naqd sotuvlar (qarz oldindan to'lovisiz)"),
        "prepayments_cash" => Tr.T("Предоплата по долгам наличными", "Карыздын алдын ала төлөмү накталай", "Debt prepayments in cash", "Nakit borç ön ödemeleri", "Naqd qarz oldindan to'lovlari"),
        "debt_payments_cash" => Tr.T("Оплата долгов наличными", "Карызды накталай төлөө", "Debt payments in cash", "Borç ödemeleri (nakit)", "Qarz to'lovlari (naqd)"),
        "returns_cash" => Tr.T("Возвраты наличными", "Накталай кайтаруулар", "Cash returns", "Nakit iadeler", "Naqd qaytarishlar"),
        ServerShiftReport.ReturnsOtherShiftRowCode => ReturnsOtherShiftReport.Label,
        "deposits" => Tr.T("Внесения", "Киргизүүлөр", "Deposits", "Para girişleri", "Kiritishlar"),
        "withdrawals" => Tr.T("Изъятия", "Алуулар", "Withdrawals", "Para çıkışları", "Olishlar"),
        "supplier_payments_cash" => Tr.T("Оплаты поставщикам из ящика", "Кассадан жеткирүүчүлөргө төлөмдөр", "Supplier payments from the drawer", "Çekmeceden tedarikçi ödemeleri", "Qutidan yetkazib beruvchilarga to'lovlar"),
        "salary_payouts_cash" => Tr.T("Зарплата из ящика", "Кассадан эмгек акы", "Salary paid from the drawer", "Çekmeceden maaş", "Qutidan ish haqi"),
        "other_cash" => Tr.T("Прочие движения наличных", "Башка накталай кыймылдар", "Other cash movements", "Diğer nakit hareketleri", "Boshqa naqd harakatlar"),
        _ => Tr.T($"Другое ({code})", $"Башка ({code})", $"Other ({code})", $"Diğer ({code})", $"Boshqa ({code})"),
    };

    private static string? Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;
}
