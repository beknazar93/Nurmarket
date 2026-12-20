namespace NurMarketKassa.Services;

// 2026-12-19 (ТЗ «ИИ-закупщик», исполнитель C): всё, что окно «ИИ-закупщик» берёт при открытии, — один готовый «снимок». Собирает его загрузчик в фоне (каталог, продажи, приходы,
// поставщики), а здесь — чистая часть: условия поставщиков для сравнения цен, подсказки «дешевле у другого» и «подорожал» по строкам. Сети и дисков тут нет.

public sealed class ProcurementSnapshot
{
    public ProcurementSnapshot(DateTime nowLocal, IReadOnlyList<ProcurementSupplierPlan> plans, ProcurementSettings settings, SupplierPriceBook book,
        IReadOnlyList<PriceRiseAlert> rises30, IReadOnlyList<PriceRiseAlert> rises90, IReadOnlyDictionary<string, MarkupAdvice>? markups = null, IReadOnlyList<string>? notes = null,
        int productsCount = 0, IReadOnlyList<ProcurementSupplier>? suppliers = null)
    {
        NowLocal = nowLocal;
        Plans = plans;
        Settings = settings;
        Book = book;
        Rises30 = rises30;
        Rises90 = rises90;
        Markups = markups ?? new Dictionary<string, MarkupAdvice>(StringComparer.OrdinalIgnoreCase);
        Notes = notes ?? Array.Empty<string>();
        ProductsCount = productsCount;
        // Поставщики без строк тоже нужны: к ним можно перенести товар («у Б дешевле»), даже если по расчёту у Б заказывать нечего.
        Suppliers = (suppliers ?? plans.Select(p => p.Supplier).ToList()).Concat(plans.Select(p => p.Supplier)).GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        var totals = plans.ToDictionary(p => p.Supplier.Id, p => p.Total, StringComparer.OrdinalIgnoreCase);
        Terms = Suppliers.ToDictionary(x => x.Id, x => new SupplierTerms(x.Id, x.Name, x.LeadDays, x.MinOrderSum, totals.GetValueOrDefault(x.Id)), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Все известные поставщики (не только те, у кого есть что заказать).</summary>
    public IReadOnlyList<ProcurementSupplier> Suppliers { get; }

    public DateTime NowLocal { get; }
    public IReadOnlyList<ProcurementSupplierPlan> Plans { get; }
    public ProcurementSettings Settings { get; }
    public SupplierPriceBook Book { get; }
    /// <summary>Подорожания за 30 и за 90 дней (по приходам; сначала самые большие).</summary>
    public IReadOnlyList<PriceRiseAlert> Rises30 { get; }
    public IReadOnlyList<PriceRiseAlert> Rises90 { get; }
    /// <summary>Совет по наценке по товару (после подорожания наценка упала ниже цели). Цену продажи не меняет.</summary>
    public IReadOnlyDictionary<string, MarkupAdvice> Markups { get; }
    /// <summary>Что не удалось загрузить (поставщики, продажи, приходы): окно пишет это сверху, расчёт идёт по тому, что есть.</summary>
    public IReadOnlyList<string> Notes { get; }
    public int ProductsCount { get; }
    public IReadOnlyDictionary<string, SupplierTerms> Terms { get; }

    /// <summary>Сеансы по поставщикам: у кого есть что заказать или есть что предложить по мин. сумме; правки владельца и подсказки уже подставлены.</summary>
    public List<ProcurementSupplierSession> CreateSessions(ProcurementDraftLedger? ledger = null)
    {
        ledger ??= new ProcurementDraftLedger();
        var orders = PurchasesStore.Orders();
        var sessions = new List<ProcurementSupplierSession>();
        foreach (var plan in Plans)
        {
            if (plan.Lines.Count == 0 && plan.MinSum.AddLines.Count == 0)
                continue;
            var s = new ProcurementSupplierSession(plan);
            var draft = ProcurementDraft.FindDraft(orders, plan.Supplier.Id);
            s.SeedFromDraft(draft, draft is null ? null : ledger.Get(draft.Id));
            Decorate(s);
            sessions.Add(s);
        }
        return sessions;
    }

    /// <summary>Подсказки по строкам сеанса: «дешевле у другого» (книга цен, ТЗ п. 3.2) и «подорожал» (п. 3.3).</summary>
    public void Decorate(ProcurementSupplierSession session)
    {
        var advice = new Dictionary<string, PriceAdvice>(StringComparer.OrdinalIgnoreCase);
        var rises = new Dictionary<string, PriceRiseAlert>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in session.Rows)
        {
            if (r.Qty <= 0)
                continue;
            var a = PriceComparison.Advise(Book, new PriceCompareLine(r.ProductId, r.Name, r.Qty, session.Supplier.Id, r.Price), Terms, Settings, NowLocal);
            if (a.Kind != PriceAdviceKind.None)
                advice[r.ProductId] = a;
        }
        foreach (var rise in Rises30)
            rises[rise.ProductId] = rise;
        session.SetAdvice(advice, rises);
    }

    /// <summary>Все предложения «Перенести N товаров к Б» по текущим строкам сеансов (ТЗ п. 3.2); самая большая экономия — первой.</summary>
    public List<PriceMoveOffer> MoveOffers(IEnumerable<ProcurementSupplierSession> sessions) =>
        PriceComparison.MoveOffers(sessions.SelectMany(s => s.Rows).Where(r => r.Qty > 0 && r.Advice is { Kind: PriceAdviceKind.Move }).Select(r => r.Advice!));

    /// <summary>Выполнить предложение: строки уезжают от текущих поставщиков к целевому (по цене целевого поставщика). Возвращает, сколько строк перенесено. Заказы не сохраняются и не отправляются.</summary>
    public int ApplyMove(PriceMoveOffer offer, List<ProcurementSupplierSession> sessions)
    {
        var target = sessions.FirstOrDefault(s => string.Equals(s.Supplier.Id, offer.SupplierId, StringComparison.OrdinalIgnoreCase));
        if (target is null && Suppliers.FirstOrDefault(x => string.Equals(x.Id, offer.SupplierId, StringComparison.OrdinalIgnoreCase)) is { } sup)
        {
            // у «Б» по расчёту заказывать нечего — для переноса заводим пустой заказ «Б»
            target = new ProcurementSupplierSession(new ProcurementSupplierPlan(sup, Array.Empty<ProcurementLine>(), 0, 0,
                new ProcurementMinSumOffer(ProcurementMinSumKind.None, sup.MinOrderSum, 0, Array.Empty<ProcurementLine>(), 0, 0, null)));
            sessions.Add(target);
        }
        var moved = 0;
        foreach (var item in offer.Items)
        {
            var from = sessions.FirstOrDefault(s => s != target && s.Rows.Any(r => string.Equals(r.ProductId, item.ProductId, StringComparison.OrdinalIgnoreCase) && r.Qty > 0));
            if (from is null || target is null)
                continue;
            if (from.TakeAway(item.ProductId) is { } row)
            {
                target.Accept(row, item.TargetPrice);
                moved++;
            }
        }
        foreach (var s in sessions)
            Decorate(s);
        return moved;
    }
}
