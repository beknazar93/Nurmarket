using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace NurMarketKassa.Services;

// 2026-12-18 (ТЗ «ИИ-контроль кассы», п. 3.3): утренняя сводка и данные для Нур Советника. Шаблон работает без ИИ и без интернета: все цифры берутся из журнала событий, счётчика чеков и отметок «проверено».
// Формулировки — «необычно», «проверьте»; о виновности не говорится. Данные покупателей (имена, телефоны) сюда не попадают: в событиях их нет (только хэш клиента), в тексте и JSON — тоже.

/// <summary>Всё, что нужно для расчёта (собирается в фоне: файлы журналов и отметок).</summary>
public sealed record CashControlSnapshot(IReadOnlyList<FraudEvent> Events, IReadOnlyList<TallyDay> Tally, IReadOnlyList<FraudReview> Reviews);

public static class CashControlData
{
    /// <summary>Собрать данные этого ПК: собственный журнал + производные (удаления, убытки, «Некорректные чеки») без повторов, счётчик чеков, отметки «проверено». Читает файлы — вызывать не на UI-потоке.</summary>
    public static CashControlSnapshot Load(FraudRules rules)
    {
        var own = FraudEventStore.ReadAll();
        var company = CompanyInfoService.LastCompany?.Id;
        var removals = CartRemovalLogStore.ReadAll().Where(x => company is null || x.CompanyId is null || x.CompanyId == company);
        var derived = FraudAnalyzer.FromRemovals(removals, rules).Concat(FraudAnalyzer.FromLoss(LossSalesStore.ReadAll(), rules)).ToList();
        try { derived.AddRange(FraudAnalyzer.FromIrregular(IrregularReceiptsStore.LoadAll())); }
        catch (Exception ex) { PosLogger.Log($"ИИ-контроль кассы: «Некорректные чеки» не прочитаны ({ex.GetType().Name}).", "WARNING"); }
        return new CashControlSnapshot(FraudAnalyzer.Merge(own, derived), CashierTally.ReadAll(), FraudReviewStore.ReadAll());
    }
}

/// <summary>Один пункт сводки: что, у кого, на сколько сом, сравнение с нормой, чеки.</summary>
public sealed record SummaryItem(string Cashier, string Kind, string What, int Count, double Amount, double UsualPerWeek, IReadOnlyList<string> Receipts, IReadOnlyList<string> SaleIds, string Text);

public sealed record CashControlSummaryResult(DateTime Day, bool Calm, IReadOnlyList<SummaryItem> Items, string Text);

public static class CashControlSummary
{
    public const int MaxItems = 3;
    private const int MaxReceiptsShown = 4;

    private static bool IsCritical(FraudEvent e) => e.Kind is FraudKinds.Shortage or FraudKinds.ReturnNoReceipt or FraudKinds.CashMismatch or FraudKinds.VoidAfterPay;

    /// <summary>Номер чека для показа: «№1182» (из поля Receipt или Subject вида «№…»).</summary>
    public static string? ReceiptOf(FraudEvent e) =>
        !string.IsNullOrWhiteSpace(e.Receipt) ? e.Receipt!.Trim() : e.Subject is { } s && s.TrimStart().StartsWith('№') ? s.Trim() : null;

    /// <summary>Сводка за вчера (<paramref name="now"/> — «сегодня»; в тестах фиксированный).</summary>
    public static CashControlSummaryResult Build(CashControlSnapshot data, DateTimeOffset now)
    {
        var today = new DateTimeOffset(now.LocalDateTime.Date, now.Offset);
        var day = today.AddDays(-1);
        var week = CashierNorm.Compute(data.Events, data.Tally, data.Reviews, today.AddDays(-7), today);
        var items = new List<SummaryItem>();

        // важное — независимо от нормы
        foreach (var e in data.Events.Where(e => e.At >= day && e.At < today && IsCritical(e) && FraudReviewStore.Factor(e, data.Reviews) > 0).OrderByDescending(e => e.Amount).Take(MaxItems))
        {
            var rc = ReceiptOf(e);
            items.Add(new SummaryItem(e.Cashier, e.Kind, FraudText.Title(e.Kind), 1, e.Amount, 0, rc is null ? [] : [rc], e.SaleId is null ? [] : [e.SaleId],
                FraudText.Describe(e) + " — " + Tr.T("проверьте", "текшериңиз", "please check", "kontrol edin", "tekshiring") + "."));
        }

        // необычное для кассира: вид действий вырос против его нормы, и вчера такое было
        foreach (var row in week.Where(r => r.Status != NormStatus.Green))
            foreach (var cell in row.Deviating)
            {
                var inWeek = row.RecentEvents.Where(e => CashierNorm.GroupOf(e.Kind) == cell.Group && FraudReviewStore.Factor(e, data.Reviews) > 0).ToList();
                if (!inWeek.Any(e => e.At >= day))
                    continue;
                var receipts = inWeek.Select(ReceiptOf).Where(r => r is not null).Select(r => r!).Distinct().ToList();
                var ids = inWeek.Select(e => e.SaleId).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).Distinct().ToList();
                var amount = Math.Round(inWeek.Sum(e => e.Amount), 2);
                items.Add(new SummaryItem(row.Cashier, cell.Group.ToString(), CashierNorm.GroupName(cell.Group), inWeek.Count, amount, cell.UsualPerWeek, receipts, ids,
                    ItemText(row.Cashier, cell.Group, inWeek.Count, amount, cell.UsualPerWeek, row.FewData, receipts)));
            }

        var top = items.Take(MaxItems).ToList();
        var calm = top.Count == 0;
        var head = Tr.T($"Контроль кассы за {day.LocalDateTime:dd.MM}", $"Кассаны көзөмөлдөө: {day.LocalDateTime:dd.MM}", $"Till control for {day.LocalDateTime:dd.MM}", $"Kasa kontrolü: {day.LocalDateTime:dd.MM}", $"Kassa nazorati: {day.LocalDateTime:dd.MM}");
        var sb = new StringBuilder();
        if (calm)
            sb.Append(Tr.T("Вчера всё спокойно: необычных действий кассиров не замечено.", "Кечээ баары тынч: кассирлердин адаттан тыш аракеттери байкалган жок.",
                "Yesterday was calm: no unusual cashier actions noticed.", "Dün her şey sakindi: kasiyerlerde olağandışı işlem görülmedi.", "Kecha hammasi tinch: kassirlarning g'ayrioddiy amallari sezilmadi."));
        else
        {
            sb.Append(head).Append(": ").AppendLine(Tr.T("есть необычное, проверьте.", "адаттан тыш нерселер бар, текшериңиз.", "something unusual, please check.", "olağandışı durumlar var, kontrol edin.", "g'ayrioddiy holatlar bor, tekshiring."));
            foreach (var i in top)
                sb.Append("• ").AppendLine(i.Text);
            sb.Append(Tr.T("Это не вывод о виновности — только отклонение от обычного. Откройте «Контроль кассы», чтобы посмотреть чеки.", "Бул күнөөлүү деген корутунду эмес — адаттан гана четтөө. Чектерди көрүү үчүн «Кассаны көзөмөлдөө» терезесин ачыңыз.",
                "This is not a conclusion about guilt — only a deviation from the usual. Open “Till control” to see the receipts.", "Bu suçluluk sonucu değil — yalnızca olağandan sapma. Fişleri görmek için «Kasa kontrolü»nü açın.", "Bu aybdorlik haqida xulosa emas — faqat odatdagidan chetlanish. Cheklarni ko'rish uchun «Kassa nazorati» oynasini oching."));
        }
        return new CashControlSummaryResult(day.LocalDateTime.Date, calm, top, sb.ToString().TrimEnd());
    }

    /// <summary>«Айбек: 6 удалений из чека за 7 дней на 4 850 сом — необычно, обычно 1 в неделю. Чеки: №1182, №1190…»</summary>
    internal static string ItemText(string cashier, NormGroup group, int count, double amount, double usualPerWeek, bool fewData, IReadOnlyList<string> receipts)
    {
        var who = StaffNames.Show(cashier);
        var what = CashierNorm.GroupName(group);
        var sum = amount > 0 ? MoneyText.Som(amount) : "";
        var usual = usualPerWeek > 0.05
            ? Tr.T($"обычно {usualPerWeek:0.#} в неделю", $"адатта жумасына {usualPerWeek:0.#}", $"usually {usualPerWeek:0.#} a week", $"genelde haftada {usualPerWeek:0.#}", $"odatda haftasiga {usualPerWeek:0.#}")
            : fewData
                ? Tr.T("мало данных, сравнение с другими кассирами", "маалымат аз, башка кассирлер менен салыштыруу", "little data, compared with other cashiers", "az veri, diğer kasiyerlerle kıyas", "ma'lumot kam, boshqa kassirlar bilan solishtirish")
                : Tr.T("обычно не бывает", "адатта болбойт", "normally none", "normalde olmaz", "odatda bo'lmaydi");
        var rc = receipts.Count == 0 ? ""
            : " " + Tr.T("Чеки: ", "Чектер: ", "Receipts: ", "Fişler: ", "Cheklar: ") + string.Join(", ", receipts.Take(MaxReceiptsShown)) + (receipts.Count > MaxReceiptsShown ? "…" : "") + ".";
        return Tr.T($"{who}: {what} за 7 дней — {count}{(sum.Length > 0 ? " на " + sum : "")}, необычно ({usual}).{rc}",
            $"{who}: 7 күндө {what} — {count}{(sum.Length > 0 ? ", " + sum : "")}, адаттан тыш ({usual}).{rc}",
            $"{who}: {what} in 7 days — {count}{(sum.Length > 0 ? ", " + sum : "")}, unusual ({usual}).{rc}",
            $"{who}: 7 günde {what} — {count}{(sum.Length > 0 ? ", " + sum : "")}, olağandışı ({usual}).{rc}",
            $"{who}: 7 kunda {what} — {count}{(sum.Length > 0 ? ", " + sum : "")}, g'ayrioddiy ({usual}).{rc}");
    }
}

/// <summary>Данные для инструментов Нур Советника <c>get_cashier_deviations</c> и <c>get_fraud_events</c>: только чтение, цифры из журнала, без данных покупателей.</summary>
public static class CashControlAdvisor
{
    public const string DeviationsTool = "get_cashier_deviations", EventsTool = "get_fraud_events";
    public const int MaxEvents = 30;

    private static readonly string[] StatusNames = ["green", "attention", "check"];

    public static JsonObject Deviations(CashControlSnapshot data, DateTime from, DateTime to, string periodLabel)
    {
        var start = new DateTimeOffset(from.Date, DateTimeOffset.Now.Offset);
        var end = new DateTimeOffset(to.Date.AddDays(1), DateTimeOffset.Now.Offset);
        var rows = CashierNorm.Compute(data.Events, data.Tally, data.Reviews, start, end);
        var list = new JsonArray();
        foreach (var r in rows)
        {
            var dev = new JsonArray();
            foreach (var c in r.Deviating)
            {
                var mine = r.RecentEvents.Where(e => CashierNorm.GroupOf(e.Kind) == c.Group && FraudReviewStore.Factor(e, data.Reviews) > 0).ToList();
                dev.Add(new JsonObject
                {
                    ["what"] = c.Group.ToString().ToLowerInvariant(),
                    ["count"] = mine.Count,
                    ["usual_per_week"] = Math.Round(c.UsualPerWeek, 1),
                    ["times_more"] = Math.Round(c.Ratio, 1),
                    ["sum"] = Math.Round(mine.Sum(e => e.Amount), 2),
                });
            }
            list.Add(new JsonObject
            {
                ["name"] = StaffNames.Show(r.Cashier),
                ["status"] = StatusNames[(int)r.Status],
                ["few_data"] = r.FewData,
                ["receipts"] = r.RecentReceipts,
                ["deviations"] = dev,
            });
        }
        return new JsonObject
        {
            ["period"] = periodLabel,
            ["note"] = "Отклонение = рост не менее чем в 2 раза и не менее 3 событий против обычного для кассира и против магазина. Это не вывод о виновности — говори «необычно», «проверьте». Все цифры — только из этого ответа.",
            ["cashiers"] = list,
        };
    }

    public static JsonObject Events(CashControlSnapshot data, DateTime from, DateTime to, string periodLabel, string? cashier, string? kind)
    {
        var start = new DateTimeOffset(from.Date, DateTimeOffset.Now.Offset);
        var end = new DateTimeOffset(to.Date.AddDays(1), DateTimeOffset.Now.Offset);
        var q = data.Events.Where(e => e.At >= start && e.At < end && FraudKinds.Weight(e.Kind) > 0);
        if (!string.IsNullOrWhiteSpace(cashier))
            q = q.Where(e => StaffNames.Show(e.Cashier).Contains(cashier.Trim(), StringComparison.CurrentCultureIgnoreCase) || FraudAnalyzer.SameCashier(e.Cashier, cashier));
        if (!string.IsNullOrWhiteSpace(kind))
            q = q.Where(e => string.Equals(e.Kind, kind.Trim(), StringComparison.OrdinalIgnoreCase));
        var all = q.OrderByDescending(e => e.At).ToList();
        var rows = new JsonArray();
        foreach (var e in all.Take(MaxEvents))
            rows.Add(new JsonObject
            {
                ["at"] = e.At.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                ["kind"] = e.Kind,
                ["title"] = FraudText.Title(e.Kind),
                ["cashier"] = StaffNames.Show(e.Cashier),
                ["sum"] = Math.Round(e.Amount, 2),
                ["receipt"] = CashControlSummary.ReceiptOf(e),
                ["sale_id"] = e.SaleId,
                ["checked_by_owner"] = FraudReviewStore.Factor(e, data.Reviews) == 0,
            });
        return new JsonObject { ["period"] = periodLabel, ["total"] = all.Count, ["shown"] = rows.Count, ["events"] = rows };
    }
}
