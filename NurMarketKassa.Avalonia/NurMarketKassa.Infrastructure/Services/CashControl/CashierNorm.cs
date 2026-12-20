namespace NurMarketKassa.Services;

// 2026-12-18 (ТЗ «ИИ-контроль кассы», п. 3.2): «норма кассира» — что необычно ДЛЯ ЭТОГО кассира. Чистые расчёты без окна, диска и сети: события, счётчик чеков и отметки «проверено» приходят параметрами.
// Для каждого кассира и вида действий (удаления, возвраты, скидки, ручные цены, ящик, отмены) считается доля событий на 100 чеков и на 10 000 сом выручки: последние дни периода против его же
// предыдущих 28 дней и против среднего по остальным кассирам магазина. Отклонение — рост не меньше чем в 2 раза И не меньше 3 событий (иначе шум). Итог по кассиру — светофор.
// Расчёт запускается в фоне (окно, сводка), никогда в потоке продажи.

/// <summary>Группа видов событий для нормы (то, что сравниваем между периодами).</summary>
public enum NormGroup { Removal, Return, Discount, ManualPrice, Drawer, Void }

/// <summary>Светофор кассира: зелёный, «обратить внимание», «проверить».</summary>
public enum NormStatus { Green, Attention, Check }

/// <summary>Строка нормы по одному виду действий одного кассира. Число событий — с учётом отметок «проверено» (дробное: «всё в порядке» делает такое же событие вдвое легче).</summary>
public sealed record NormCell(NormGroup Group, double Recent, double RecentPer100, double RecentPer10k, double Base, double BasePer100, double BasePer10k,
    double StorePer100, double StorePer10k, double Ratio, bool Deviates, double Amount, double UsualPerWeek);

/// <summary>Кассир в светофоре. FewData — меньше <see cref="CashierNorm.MinReceipts"/> чеков: сравнение только с магазином.</summary>
public sealed record CashierNormRow(string Cashier, NormStatus Status, bool FewData, int RecentReceipts, double RecentRevenue, int BaseReceipts, IReadOnlyList<NormCell> Cells, IReadOnlyList<FraudEvent> RecentEvents)
{
    public IEnumerable<NormCell> Deviating => Cells.Where(c => c.Deviates);
}

public static class CashierNorm
{
    /// <summary>Меньше стольких чеков (за период и предыдущие 28 дней) — «мало данных».</summary>
    public const int MinReceipts = 50;
    /// <summary>Сколько предыдущих дней служит нормой самого кассира.</summary>
    public const int BaseDays = 28;
    /// <summary>Отклонение — рост не меньше чем во столько раз…</summary>
    public const double MinRatio = 2.0;
    /// <summary>…и не меньше стольких событий.</summary>
    public const double MinEvents = 3.0;

    public static NormGroup? GroupOf(string kind) => kind switch
    {
        FraudKinds.Removal => NormGroup.Removal,
        FraudKinds.Return or FraudKinds.ReturnNoReceipt or FraudKinds.ReturnSoon or FraudKinds.ReturnCashForCard => NormGroup.Return,
        FraudKinds.Discount or FraudKinds.SameClientDiscount => NormGroup.Discount,
        FraudKinds.PriceChange or FraudKinds.ManualPriceOften => NormGroup.ManualPrice,
        FraudKinds.DrawerNoSale => NormGroup.Drawer,
        FraudKinds.VoidAfterPay => NormGroup.Void,
        _ => null,
    };

    public static string GroupName(NormGroup g) => g switch
    {
        NormGroup.Removal => Tr.T("удаления из чека", "чектен өчүрүүлөр", "removals from receipts", "fişten silmeler", "chekdan o'chirishlar"),
        NormGroup.Return => Tr.T("возвраты", "кайтаруулар", "returns", "iadeler", "qaytarishlar"),
        NormGroup.Discount => Tr.T("скидки", "арзандатуулар", "discounts", "indirimler", "chegirmalar"),
        NormGroup.ManualPrice => Tr.T("ручные цены", "кол менен коюлган баалар", "manual prices", "elle fiyatlar", "qo'lda narxlar"),
        NormGroup.Drawer => Tr.T("ящик без продажи", "сатуусуз кутуча", "drawer without a sale", "satışsız çekmece", "sotuvsiz tortma"),
        _ => Tr.T("отмены после оплаты", "төлөмдөн кийинки жокко чыгаруулар", "cancellations after payment", "ödemeden sonra iptaller", "to'lovdan keyingi bekor qilishlar"),
    };

    /// <summary>Считать ли событие в норму: у события есть группа и вес (PIN-подтверждённое старшим — не считается).</summary>
    private static bool Counts(FraudEvent e) => FraudKinds.Weight(e.Kind) > 0 && GroupOf(e.Kind) is not null;

    /// <summary>Светофор по всем кассирам, у которых были чеки или события за период [<paramref name="from"/>, <paramref name="to"/>); норма — 28 дней до <paramref name="from"/>.
    /// Сначала самые подозрительные.</summary>
    public static List<CashierNormRow> Compute(IEnumerable<FraudEvent> events, IEnumerable<TallyDay> tally, IReadOnlyList<FraudReview> reviews, DateTimeOffset from, DateTimeOffset to)
    {
        var baseFrom = from.AddDays(-BaseDays);
        // одно событие с одним Id (например «ящик без продажи» за смену, дописывавшееся несколько раз) считается один раз — самое свежее
        var evs = events.Where(Counts).Where(e => e.At >= baseFrom && e.At < to).GroupBy(e => e.Id, StringComparer.Ordinal).Select(g => g.OrderByDescending(e => e.At).First()).ToList();
        var days = tally.ToList();

        static string Key(string? c) => FraudAnalyzer.CashierKey(c).ToUpperInvariant();
        var lastDay = to.AddTicks(-1).LocalDateTime.Date;
        bool InRecent(string day) => DateTime.TryParse(day, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) && d >= from.LocalDateTime.Date && d <= lastDay;
        bool InBase(string day) => DateTime.TryParse(day, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) && d >= baseFrom.LocalDateTime.Date && d < from.LocalDateTime.Date;

        var cashiers = days.Where(d => InRecent(d.Day) || InBase(d.Day)).Select(d => d.Cashier).Concat(evs.Select(e => e.Cashier))
            .Select(FraudAnalyzer.CashierKey).GroupBy(Key).Select(g => g.First()).ToList();

        // числитель и знаменатель по каждому кассиру
        (int Receipts, double Revenue) Sum(string cashier, Func<string, bool> inPeriod) =>
            days.Where(d => Key(d.Cashier) == Key(cashier) && inPeriod(d.Day)).Aggregate((0, 0.0), (a, d) => (a.Item1 + d.Receipts, a.Item2 + d.Revenue));

        double Count(string cashier, NormGroup g, bool recent) =>
            evs.Where(e => Key(e.Cashier) == Key(cashier) && GroupOf(e.Kind) == g && (recent ? e.At >= from : e.At < from))
               .Sum(e => FraudReviewStore.Factor(e, reviews));

        var rows = new List<CashierNormRow>();
        foreach (var cashier in cashiers)
        {
            var (recentReceipts, recentRevenue) = Sum(cashier, InRecent);
            var (baseReceipts, baseRevenue) = Sum(cashier, InBase);
            var few = recentReceipts + baseReceipts < MinReceipts;
            // остальные кассиры магазина — «среднее по магазину» (самого кассира в нём нет, иначе он сравнивается с собой)
            var otherRecent = cashiers.Where(c => Key(c) != Key(cashier)).Select(c => Sum(c, InRecent)).Aggregate((0, 0.0), (a, x) => (a.Item1 + x.Receipts, a.Item2 + x.Revenue));
            var cells = new List<NormCell>();
            foreach (var g in Enum.GetValues<NormGroup>())
            {
                var recent = Count(cashier, g, true);
                var baseCount = Count(cashier, g, false);
                var storeCount = cashiers.Where(c => Key(c) != Key(cashier)).Sum(c => Count(c, g, true));
                var amount = evs.Where(e => Key(e.Cashier) == Key(cashier) && GroupOf(e.Kind) == g && e.At >= from && FraudReviewStore.Factor(e, reviews) > 0).Sum(e => e.Amount);
                var cell = Cell(g, recent, baseCount, amount, recentReceipts, recentRevenue, baseReceipts, baseRevenue, storeCount, otherRecent.Item1, otherRecent.Item2, few, from, to);
                cells.Add(cell);
            }
            var deviating = cells.Where(c => c.Deviates).ToList();
            var status = deviating.Count == 0 ? NormStatus.Green
                : deviating.Count >= 2 || deviating.Any(c => c.Ratio >= 4 && c.Recent >= 5) ? NormStatus.Check
                : NormStatus.Attention;
            if (few && status == NormStatus.Check)
                status = NormStatus.Attention; // мало данных — «проверить» не ставим: нормы кассира ещё нет
            var recentEvents = evs.Where(e => Key(e.Cashier) == Key(cashier) && e.At >= from).OrderByDescending(e => e.At).ToList();
            rows.Add(new CashierNormRow(cashier, status, few, recentReceipts, recentRevenue, baseReceipts, cells, recentEvents));
        }
        return rows.OrderByDescending(r => r.Status).ThenByDescending(r => r.Cells.Sum(c => c.Recent)).ThenBy(r => r.Cashier, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Одна ячейка нормы (чистая: проверяется тестами). Отклонение = (рост против себя ≥ 2× — или против магазина ≥ 2×) И событий за период ≥ 3.
    /// «Против себя» не считается у нового кассира (мало данных) — только против магазина.</summary>
    internal static NormCell Cell(NormGroup g, double recent, double baseCount, double amount, int recentReceipts, double recentRevenue, int baseReceipts, double baseRevenue,
        double storeCount, int storeReceipts, double storeRevenue, bool fewData, DateTimeOffset from, DateTimeOffset to)
    {
        static double Per100(double n, int receipts) => receipts > 0 ? n / receipts * 100 : 0;
        static double Per10k(double n, double revenue) => revenue > 0 ? n / revenue * 10000 : 0;
        var r100 = Per100(recent, recentReceipts);
        var r10k = Per10k(recent, recentRevenue);
        var b100 = Per100(baseCount, baseReceipts);
        var b10k = Per10k(baseCount, baseRevenue);
        var s100 = Per100(storeCount, storeReceipts);
        var s10k = Per10k(storeCount, storeRevenue);

        // Во сколько раз выросло. Нормы не было (0 событий) — любой рост «бесконечен»; чеков нет вовсе — сравниваем просто числа в неделю.
        double Growth(double now, double was, double nowDen, double wasDen)
        {
            if (nowDen > 0 && wasDen > 0)
                return was > 0 ? now / was : now > 0 ? double.PositiveInfinity : 0;
            return 0;
        }
        var days = Math.Max(1.0, (to - from).TotalDays);
        var recentPerWeek = recent / days * 7;
        var usualPerWeek = baseCount / BaseDays * 7;
        var vsSelf = fewData ? 0 : Math.Max(Growth(r100, b100, recentReceipts, baseReceipts), Growth(r10k, b10k, recentRevenue, baseRevenue));
        if (!fewData && recentReceipts == 0 && baseReceipts == 0) // чеков кассы нет (счётчика ещё нет) — по неделям
            vsSelf = usualPerWeek > 0 ? recentPerWeek / usualPerWeek : recent > 0 ? double.PositiveInfinity : 0;
        var vsStore = storeReceipts > 0 || storeRevenue > 0 ? Math.Max(Growth(r100, s100, recentReceipts, storeReceipts), Growth(r10k, s10k, recentRevenue, storeRevenue)) : 0;
        var ratio = Math.Max(vsSelf, vsStore);
        var deviates = recent >= MinEvents && ratio >= MinRatio;
        return new NormCell(g, recent, r100, r10k, baseCount, b100, b10k, s100, s10k, double.IsInfinity(ratio) ? 99 : ratio, deviates, amount, usualPerWeek);
    }

    /// <summary>Баллы кассира за период с учётом «проверено» (событие, отмеченное владельцем, — 0; такое же в следующие 30 дней — вдвое меньше).</summary>
    public static List<CashierScore> WeightedScore(IEnumerable<FraudEvent> events, DateTimeOffset from, DateTimeOffset to, IReadOnlyList<FraudReview> reviews) =>
        events.Where(e => e.At >= from && e.At < to && FraudKinds.Weight(e.Kind) > 0)
            .GroupBy(e => FraudAnalyzer.CashierKey(e.Cashier), StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new CashierScore(g.Key, (int)Math.Round(g.Sum(e => FraudReviewStore.Weight(e, reviews)), MidpointRounding.AwayFromZero),
                g.Count(e => FraudReviewStore.Factor(e, reviews) > 0), g.Where(e => FraudReviewStore.Factor(e, reviews) > 0).Sum(e => e.Amount)))
            .OrderByDescending(s => s.Points).ThenByDescending(s => s.Amount).ToList();
}
