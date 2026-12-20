namespace NurMarketKassa.Services;

// 2026-12-19 (ТЗ «ИИ-закупщик», исполнитель C, п. 4): «сеанс» окна «ИИ-закупщик» по одному поставщику — что владелец видит и правит до того, как нажмёт «Создать черновик заказа».
// Расчёт делает ядро (ProcurementPlanner), здесь только правки владельца: количество в строке, выбор по мин. сумме, перенос строки к другому поставщику, итог, сохранение черновика
// через ProcurementDraft.Merge (повторный сбор не затирает правки). Окна и сети здесь нет — всё проверяется тестами без интерфейса. Цену продажи и склад код не трогает.

/// <summary>Строка заказа в окне: строка плана (<see cref="Line"/>; null — строку перенесли сюда от другого поставщика) и то, что владелец поставил в «Заказать».</summary>
public sealed class ProcurementRow
{
    public ProcurementRow(string productId, string name, string unit, double qty, double price, ProcurementLine? line, bool moved = false)
    {
        ProductId = productId;
        Name = name;
        Unit = unit;
        AiQty = qty;
        Qty = qty;
        Price = price;
        Line = line;
        Moved = moved;
    }

    public string ProductId { get; }
    public string Name { get; }
    public string Unit { get; }
    /// <summary>Сколько предложил агент (до правки владельца).</summary>
    public double AiQty { get; }
    public double Qty { get; set; }
    public double Price { get; set; }
    public ProcurementLine? Line { get; }
    /// <summary>Строка перенесена от другого поставщика (предложение «Дешевле у другого»).</summary>
    public bool Moved { get; }
    /// <summary>Подсказка «У “Б” дешевле на N сом» (предложение переноса, ТЗ п. 3.2); ничего не меняет, пока владелец не нажал «Перенести».</summary>
    public PriceAdvice? Advice { get; set; }
    /// <summary>Подорожание закупочной цены (ТЗ п. 3.3), если есть.</summary>
    public PriceRiseAlert? Rise { get; set; }
    public ProcurementNotes Notes => Line?.Notes ?? ProcurementNotes.None;
    public double Sum => Price > 0 ? ReceivingPricing.LineTotal(Qty, Price) : 0;
    public bool Edited => Math.Abs(Qty - AiQty) > 0.0005;
}

public sealed class ProcurementSupplierSession
{
    private const double Eps = 0.0005;
    private readonly Dictionary<string, double> _edits = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ProcurementRow> _moved = new();
    private readonly Dictionary<string, PriceAdvice> _advice = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PriceRiseAlert> _rises = new(StringComparer.OrdinalIgnoreCase);

    public ProcurementSupplierSession(ProcurementSupplierPlan plan, ProcurementMinSumChoice choice = ProcurementMinSumChoice.AsIs)
    {
        Plan = plan;
        Choice = choice;
        Rebuild();
    }

    public ProcurementSupplierPlan Plan { get; }
    public ProcurementSupplier Supplier => Plan.Supplier;
    /// <summary>Выбор владельца по мин. сумме. По умолчанию «как есть»: добавлять товары сверх расчёта агент сам не вправе (ТЗ п. 2.10 — выбирает владелец).</summary>
    public ProcurementMinSumChoice Choice { get; private set; }
    public IReadOnlyList<ProcurementRow> Rows { get; private set; } = Array.Empty<ProcurementRow>();
    /// <summary>Номер уже существующего черновика агента по этому поставщику (null — будет новый).</summary>
    public string? ExistingDraftNumber { get; private set; }

    public double Total => Math.Round(Rows.Where(r => r.Qty > Eps).Sum(r => r.Sum), 2, MidpointRounding.AwayFromZero);
    public int Positions => Rows.Count(r => r.Qty > Eps);
    public int CriticalCount => Rows.Count(r => r.Qty > Eps && (r.Line?.IsCritical ?? false));
    public bool HasNoPrice => Rows.Any(r => r.Qty > Eps && r.Price <= 0);
    /// <summary>Сколько не хватает до минимальной суммы поставщика (0 — минимума нет или он набран).</summary>
    public double Shortfall => Supplier.MinOrderSum > 0 ? Math.Max(0, Math.Round(Supplier.MinOrderSum - Total, 2)) : 0;

    public void SetChoice(ProcurementMinSumChoice choice)
    {
        if (choice == Choice)
            return;
        Choice = choice;
        Rebuild();
    }

    /// <summary>Количество в строке (0 — убрать строку из заказа). Отрицательное и нечисло — 0; до 0,001, как в «Рекомендуемом заказе».</summary>
    public void SetQty(string productId, double qty)
    {
        var q = double.IsFinite(qty) && qty > 0 ? Math.Round(qty, 3) : 0;
        _edits[productId] = q;
        if (Rows.FirstOrDefault(r => string.Equals(r.ProductId, productId, StringComparison.OrdinalIgnoreCase)) is { } row)
            row.Qty = q;
    }

    /// <summary>Подсказки «дешевле у другого» и «подорожал» по товарам; вызывается при расчёте окна, потом можно менять строки без пересчёта.</summary>
    public void SetAdvice(IReadOnlyDictionary<string, PriceAdvice> advice, IReadOnlyDictionary<string, PriceRiseAlert> rises)
    {
        _advice.Clear();
        foreach (var kv in advice)
            _advice[kv.Key] = kv.Value;
        _rises.Clear();
        foreach (var kv in rises)
            _rises[kv.Key] = kv.Value;
        foreach (var r in Rows)
            Decorate(r);
    }

    private void Decorate(ProcurementRow r)
    {
        r.Advice = _advice.TryGetValue(r.ProductId, out var a) && a.Kind != PriceAdviceKind.None ? a : null;
        r.Rise = _rises.TryGetValue(r.ProductId, out var s) ? s : null;
    }

    /// <summary>Строку принял другой поставщик (перенос): здесь она убирается (количество 0), у принимающего — добавляется своя.</summary>
    public ProcurementRow? TakeAway(string productId)
    {
        var row = Rows.FirstOrDefault(r => string.Equals(r.ProductId, productId, StringComparison.OrdinalIgnoreCase));
        if (row is null || row.Qty <= Eps)
            return null;
        var copy = new ProcurementRow(row.ProductId, row.Name, row.Unit, row.Qty, row.Price, row.Line, true);
        SetQty(productId, 0);
        if (_moved.RemoveAll(m => string.Equals(m.ProductId, productId, StringComparison.OrdinalIgnoreCase)) > 0)
            Rebuild();
        return copy;
    }

    /// <summary>Принять строку, перенесённую от другого поставщика; цена — предложенная новым поставщиком.</summary>
    public void Accept(ProcurementRow moved, double price)
    {
        var existing = Rows.FirstOrDefault(r => string.Equals(r.ProductId, moved.ProductId, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            SetQty(existing.ProductId, existing.Qty + moved.Qty); // товар уже в заказе — количество складывается
            return;
        }
        var row = new ProcurementRow(moved.ProductId, moved.Name, moved.Unit, moved.Qty, price > 0 ? price : moved.Price, null, true);
        _moved.Add(row);
        Rebuild();
        if (Rows.FirstOrDefault(r => string.Equals(r.ProductId, moved.ProductId, StringComparison.OrdinalIgnoreCase)) is { } added)
            Decorate(added);
    }

    private void Rebuild()
    {
        var rows = new List<ProcurementRow>();
        foreach (var l in ProcurementPlanner.Resolve(Plan, Choice))
        {
            var row = new ProcurementRow(l.Product.Id, l.Product.Name, l.Product.Unit, l.Qty, l.Price, l);
            if (_edits.TryGetValue(row.ProductId, out var q))
                row.Qty = q;
            Decorate(row);
            rows.Add(row);
        }
        foreach (var m in _moved)
            if (!rows.Any(r => string.Equals(r.ProductId, m.ProductId, StringComparison.OrdinalIgnoreCase)))
            {
                Decorate(m);
                rows.Add(m);
            }
        Rows = rows;
    }

    /// <summary>Подхватить правки владельца из уже сохранённого черновика агента (количество, удалённая строка), чтобы окно показывало то, что в черновике.
    /// <paramref name="aiQty"/> — «что агент записал» (<see cref="ProcurementDraftLedger"/>); null — запись потеряна, любая строка черновика считается правкой владельца.</summary>
    public void SeedFromDraft(PurchaseOrder? draft, IReadOnlyDictionary<string, double>? aiQty)
    {
        ExistingDraftNumber = draft?.Number;
        if (draft is null)
            return;
        foreach (var row in Rows.Where(r => !r.Moved).ToList())
        {
            var line = draft.Lines.FirstOrDefault(l => string.Equals(l.ProductId, row.ProductId, StringComparison.OrdinalIgnoreCase));
            double? ai = aiQty is not null && aiQty.TryGetValue(row.ProductId, out var a) ? a : null;
            if (line is not null && (ai is null || Math.Abs(line.Qty - ai.Value) > Eps))
                _edits[row.ProductId] = line.Qty; // правка владельца (или запись агента потеряна)
            else if (line is null && ai is not null)
                _edits[row.ProductId] = 0; // владелец убрал строку
        }
        Rebuild();
    }

    /// <summary>Создать или обновить черновик заказа агента (ничего не отправляется): план агента сливается с существующим черновиком, правки владельца из окна поверх. null — нечего сохранять.
    /// Запись «что агент записал» обновляется, чтобы следующий сбор не затёр правки.</summary>
    public PurchaseOrder? SaveDraft(ProcurementDraftLedger ledger, string author = "")
    {
        if (Positions == 0)
            return null;
        var existing = ProcurementDraft.FindDraft(PurchasesStore.Orders(), Supplier.Id);
        var aiQty = existing is null ? null : ledger.Get(existing.Id);
        var planned = ProcurementPlanner.Resolve(Plan, Choice);
        var merged = ProcurementDraft.Merge(existing, Supplier, planned, aiQty);
        var order = merged.Order;
        foreach (var row in Rows)
        {
            var line = order.Lines.FirstOrDefault(l => string.Equals(l.ProductId, row.ProductId, StringComparison.OrdinalIgnoreCase));
            if (row.Qty <= Eps)
            {
                if (line is not null)
                    order.Lines.Remove(line); // владелец убрал строку; запись агента её помнит — заново не вернётся
                continue;
            }
            if (line is null)
                order.Lines.Add(new PurchaseOrderLine { ProductId = row.ProductId, Name = row.Name, Unit = row.Unit, Qty = row.Qty, Price = row.Price });
            else
            {
                line.Qty = row.Qty;
                if (row.Price > 0 && (row.Moved || line.Price <= 0))
                    line.Price = row.Price;
            }
        }
        if (order.SupplierPhone.Length == 0)
            order.SupplierPhone = Supplier.Phone;
        if (author.Length > 0 && order.Author.Length == 0)
            order.Author = author;
        var saved = PurchasesStore.SaveOrder(order);
        ledger.Set(saved.Id, merged.AiQty);
        ExistingDraftNumber = saved.Number;
        return saved;
    }
}

/// <summary>Заказ, который не привезли в срок (ТЗ п. 4.4): отправлен, ожидаемая дата (отправка + срок поставки) прошла, принят не весь.</summary>
public sealed record ProcurementOverdueOrder(PurchaseOrder Order, DateTime ExpectedDate);

public static class ProcurementWorkflow
{
    /// <summary>Ожидаемая дата заказа: день отправки + срок поставки поставщика.</summary>
    public static DateTime ExpectedDate(PurchaseOrder order, int leadDays) => (order.SentAt ?? order.UpdatedAt).Date.AddDays(Math.Max(0, leadDays));

    /// <summary>Отправленные заказы, ожидаемая дата которых уже прошла (сегодня позже неё), а товар принят не весь. Самые давние — первыми.</summary>
    public static List<ProcurementOverdueOrder> NotDelivered(IEnumerable<PurchaseOrder> orders, Func<string, int> leadDaysOf, DateTime today) =>
        orders.Where(o => o.Status is "sent" or "partial" && o.State is "sent" or "partial" && o.Lines.Any(l => l.Left > 0))
            .Select(o => new ProcurementOverdueOrder(o, ExpectedDate(o, leadDaysOf(o.SupplierId))))
            .Where(x => today.Date > x.ExpectedDate)
            .OrderBy(x => x.ExpectedDate).ToList();

    /// <summary>Отметить заказ «Отправлен» (SentAt ставит журнал закупок). Вызывать только после того, как владелец подтвердил отправку; сам заказ уходит поставщику руками владельца (WhatsApp/PDF).</summary>
    public static void MarkSent(string orderId) => PurchasesStore.SetOrderStatus(orderId, "sent");
}
