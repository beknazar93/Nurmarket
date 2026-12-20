using System.Text.Json;

namespace NurMarketKassa.Services;

// 2026-12-19 (ТЗ «ИИ-закупщик», п. 4.1, тест 8.16): черновики заказов агента. Повторный сбор ОБНОВЛЯЕТ черновик агента, а не плодит дубли, и не перезаписывает то, что
// владелец поправил (количество, удалённая или добавленная строка). Чтобы отличить правку владельца, рядом с журналом закупок хранится «что агент записал в последний раз»
// (procurement-drafts.json: заказ → товар → количество) — схема purchases.json и базы pos_local.db не меняется. Ничего не отправляется и не сохраняется без вызова окна.

/// <summary>Результат слияния: заказ для <c>PurchasesStore.SaveOrder</c> и запись «что агент записал» (после SaveOrder сохранить через <see cref="ProcurementDraftLedger.Set"/>
/// под <c>Order.Id</c> — у нового заказа Id появляется только при сохранении).</summary>
public sealed record ProcurementDraftResult(PurchaseOrder Order, Dictionary<string, double> AiQty, bool IsNew, int Updated, int Added, int Removed, int KeptOwnerEdits);

public static class ProcurementDraft
{
    /// <summary>Свой черновик агента по поставщику: статус draft, автор «ИИ-закупщик». Отправленные/принятые заказы не трогаются — под новый сбор создаётся новый черновик.</summary>
    public static PurchaseOrder? FindDraft(IEnumerable<PurchaseOrder> orders, string supplierId) =>
        orders.Where(o => o.Status == "draft" && o.State == "draft" && o.Author == ProcurementPlanner.DraftAuthor
                && string.Equals(o.SupplierId, supplierId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(o => o.UpdatedAt).FirstOrDefault();

    /// <summary>Строка заказа из строки плана (код — штрихкод/код товара не знаем, берём Id товара как в «Заказе по минимуму»: поле Code заполнит окно, если есть).</summary>
    public static PurchaseOrderLine ToOrderLine(ProcurementLine l) =>
        new() { ProductId = l.Product.Id, Name = l.Product.Name, Unit = l.Product.Unit, Qty = l.Qty, Price = l.Price };

    /// <summary>Слить свежий план с существующим черновиком агента. <paramref name="existing"/> == null — новый черновик. <paramref name="aiQty"/> — что агент записал в прошлый раз
    /// (из <see cref="ProcurementDraftLedger"/>; null — не знаем: тогда любая строка черновика считается правкой владельца и не перезаписывается).
    /// Правила: строка, количество которой совпадает с записью агента, — «не тронута» → обновляется по плану или уходит, если больше не нужна; количество отличается — правка
    /// владельца, остаётся как есть; строки нет в записи агента — добавил владелец, остаётся; строка из записи агента отсутствует в черновике — удалил владелец, заново не добавляется.</summary>
    public static ProcurementDraftResult Merge(PurchaseOrder? existing, ProcurementSupplier supplier, IReadOnlyList<ProcurementLine> planned, IReadOnlyDictionary<string, double>? aiQty)
    {
        var plan = planned.Where(l => l.Qty > 0.0005).GroupBy(l => l.Product.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var newAi = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var isNew = existing is null;
        var order = existing ?? new PurchaseOrder
        {
            SupplierId = supplier.Id,
            SupplierName = supplier.Name,
            SupplierPhone = supplier.Phone,
            Author = ProcurementPlanner.DraftAuthor,
            Note = Tr.T("Собран ИИ-закупщиком", "ИИ-закупщик тарабынан түзүлдү", "Prepared by AI Buyer", "Yapay zekâ satın almacı hazırladı", "AI xaridor tomonidan tayyorlandi"),
        };
        int updated = 0, added = 0, removed = 0, kept = 0;
        var result = new List<PurchaseOrderLine>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in order.Lines)
        {
            seen.Add(line.ProductId);
            double? ai = aiQty is not null && aiQty.TryGetValue(line.ProductId, out var a) ? a : null;
            if (ai is null || Math.Abs(line.Qty - ai.Value) > 0.0005)
            {
                result.Add(line); // правка или строка владельца
                kept++;
                if (ai is { } old)
                    newAi[line.ProductId] = old; // запись агента остаётся прежней — строка и дальше «правлена»
                continue;
            }
            if (plan.TryGetValue(line.ProductId, out var p))
            {
                if (Math.Abs(line.Qty - p.Qty) > 0.0005 || Math.Abs(line.Price - p.Price) > 0.0001)
                    updated++;
                line.Qty = p.Qty;
                if (p.Price > 0)
                    line.Price = p.Price;
                result.Add(line);
                newAi[line.ProductId] = p.Qty;
            }
            else
                removed++; // агенту строка больше не нужна, владелец её не трогал
        }
        foreach (var p in plan.Values)
        {
            if (seen.Contains(p.Product.Id))
                continue;
            if (aiQty is not null && aiQty.ContainsKey(p.Product.Id))
            {
                newAi[p.Product.Id] = aiQty[p.Product.Id]; // владелец эту строку удалил — не возвращаем
                continue;
            }
            result.Add(ToOrderLine(p));
            newAi[p.Product.Id] = p.Qty;
            added++;
        }
        // удалённые владельцем строки, которых уже нет в плане, тоже остаются в записи — иначе потом вернутся
        if (aiQty is not null)
            foreach (var kv in aiQty)
                if (!seen.Contains(kv.Key) && !newAi.ContainsKey(kv.Key))
                    newAi[kv.Key] = kv.Value;
        order.Lines = result;
        return new ProcurementDraftResult(order, newAi, isNew, updated, added, removed, kept);
    }
}

/// <summary>Запись «что агент записал в черновик» (заказ → товар → количество): procurement-drafts.json рядом с журналом закупок (<see cref="PurchasesStore.StorageDir"/>, через AppPaths).
/// Ошибки чтения/записи не бросаются (нет записи — черновик считается «правленным владельцем», ничего не затирается).</summary>
public sealed class ProcurementDraftLedger
{
    private readonly string? _dir;
    private readonly object _gate = new();

    public ProcurementDraftLedger(string? dir = null) => _dir = dir;

    private string FilePath => Path.Combine(_dir ?? PurchasesStore.StorageDir, "procurement-drafts.json");

    public Dictionary<string, Dictionary<string, double>> LoadAll()
    {
        lock (_gate)
        {
            try
            {
                if (AtomicFile.ReadAllText(FilePath) is { } text && JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, double>>>(text) is { } d)
                    return d.ToDictionary(p => p.Key, p => new Dictionary<string, double>(p.Value, StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"ИИ-закупщик: записи черновиков не прочитаны ({ex.Message}).", "WARNING");
            }
            return new();
        }
    }

    public Dictionary<string, double>? Get(string orderId) => LoadAll().TryGetValue(orderId, out var m) ? m : null;

    public void Set(string orderId, IReadOnlyDictionary<string, double> aiQty)
    {
        lock (_gate)
        {
            var all = LoadAll();
            all[orderId] = new Dictionary<string, double>(aiQty, StringComparer.OrdinalIgnoreCase);
            Write(all);
        }
    }

    public void Remove(string orderId)
    {
        lock (_gate)
        {
            var all = LoadAll();
            if (all.Remove(orderId))
                Write(all);
        }
    }

    /// <summary>Убрать записи заказов, которых больше нет в журнале закупок (чистка, чтобы файл не рос).</summary>
    public void Prune(IEnumerable<string> existingOrderIds)
    {
        lock (_gate)
        {
            var keep = new HashSet<string>(existingOrderIds, StringComparer.OrdinalIgnoreCase);
            var all = LoadAll();
            if (all.Keys.Where(k => !keep.Contains(k)).ToList() is { Count: > 0 } drop)
            {
                foreach (var k in drop)
                    all.Remove(k);
                Write(all);
            }
        }
    }

    private void Write(Dictionary<string, Dictionary<string, double>> all)
    {
        try
        {
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(all));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-закупщик: записи черновиков не сохранены ({ex.Message}).", "WARNING");
        }
    }
}
