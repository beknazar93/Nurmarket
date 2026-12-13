using NurMarketKassa.Services.Api;

#nullable enable

namespace NurMarketKassa.Services;

/// <summary>Продажи по товарам для аналитики туш. <see cref="FromServer"/> — взяты с сервера (все кассы компании); иначе — только этого ПК (<see cref="Complete"/> = false: данные неполные).
/// <see cref="Note"/> — почему неполные (для показа).</summary>
public sealed record CarcassSalesData(IReadOnlyDictionary<string, IReadOnlyList<CarcassSale>> ByProduct, bool Complete, bool FromServer, string Note = "");

public interface ICarcassSalesSource
{
    /// <summary>Продажи и возвраты покупателей по товарам с <paramref name="since"/> (местное время). Не бросает исключений сети: при отказе сервера отдаёт продажи этого ПК.</summary>
    Task<CarcassSalesData> LoadAsync(IReadOnlyCollection<string> productIds, DateTime since, CancellationToken ct);
}

/// <summary>2026-12-12: продажи для аналитики туш берутся с СЕРВЕРА — журнал движения каждого товара (api/main/products/{id}/history/, виды «продажа» и «возврат покупателем»; цена в операции —
/// цена продажи), поэтому учитываются продажи со ВСЕХ касс компании. Сервер не ответил или ответил неполно — продажи этого ПК из локальной истории (<see cref="SoldLineItemsStore"/>) с пометкой «неполные данные».</summary>
public sealed class CarcassSalesSource(NurMarketApiClient? api, Func<IReadOnlyList<(string ProductId, double Quantity, double UnitPrice, DateTime SoldAtUtc)>>? localOverride = null) : ICarcassSalesSource
{
    private const int HistoryPages = 30;

    public async Task<CarcassSalesData> LoadAsync(IReadOnlyCollection<string> productIds, DateTime since, CancellationToken ct)
    {
        var ids = productIds.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0)
            return new CarcassSalesData(new Dictionary<string, IReadOnlyList<CarcassSale>>(), true, true);
        string reason;
        if (api is not null)
        {
            try
            {
                var server = await FromServerAsync(api, ids, since, ct).ConfigureAwait(false);
                if (server is not null)
                    return server;
                reason = Tr.T("сервер не прислал количество или цену продаж", "сервер сатуулардын санын же баасын жиберген жок", "the server did not send the quantity or price of sales", "sunucu satış miktarını veya fiyatını göndermedi", "server sotuvlar sonini yoki narxini yubormadi");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                PosLogger.Log($"Туши: продажи с сервера не прочитаны ({ex.GetType().Name}: {ex.Message}) — берём продажи этого ПК.", "WARNING");
                reason = Tr.T("нет связи с сервером", "сервер менен байланыш жок", "no connection to the server", "sunucu bağlantısı yok", "server bilan aloqa yo'q");
            }
        }
        else
            reason = Tr.T("сервер недоступен", "сервер жеткиликсиз", "the server is unavailable", "sunucu kullanılamıyor", "server mavjud emas");
        return Local(ids, since, reason);
    }

    private static async Task<CarcassSalesData?> FromServerAsync(NurMarketApiClient api, List<string> ids, DateTime since, CancellationToken ct)
    {
        var source = new ProductHistoryApi(api);
        var result = new Dictionary<string, IReadOnlyList<CarcassSale>>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
        {
            var events = new List<CarcassSale>();
            foreach (var group in new[] { ProductMovementGroup.Sale, ProductMovementGroup.Return })
            {
                var loaded = 0;
                var complete = false;
                for (var page = 1; page <= HistoryPages; page++)
                {
                    var p = await source.MovementsAsync(id, page, 200, since.Date, group, ct).ConfigureAwait(false);
                    foreach (var m in p.Rows)
                    {
                        if (m.At.LocalDateTime < since)
                            continue;
                        if (m.Quantity is not { } qty || m.Price is not { } price)
                            return null; // количество или цена скрыты — выручку честно посчитать нельзя
                        var q = (decimal)Math.Abs(qty);
                        events.Add(new CarcassSale(m.At.LocalDateTime, group == ProductMovementGroup.Sale ? q : -q, (decimal)price));
                    }
                    var before = loaded;
                    loaded += p.Received;
                    if (!p.HasMore(before))
                    {
                        complete = true;
                        break;
                    }
                }
                if (!complete)
                    return null; // операций слишком много — прочитаны не все
            }
            result[id] = events;
        }
        return new CarcassSalesData(result, true, true);
    }

    private CarcassSalesData Local(List<string> ids, DateTime since, string reason)
    {
        var wanted = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
        var map = new Dictionary<string, List<CarcassSale>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var rows = localOverride is not null
                ? localOverride()
                : SoldLineItemsStore.LoadWithPriceSince(since.ToUniversalTime()).Select(r => (r.ProductId, r.Quantity, r.UnitPrice, SoldAtUtc: r.SoldAt)).ToList();
            foreach (var r in rows)
            {
                if (!wanted.Contains(r.ProductId) || r.Quantity == 0)
                    continue;
                if (!map.TryGetValue(r.ProductId, out var list))
                    map[r.ProductId] = list = new List<CarcassSale>();
                list.Add(new CarcassSale(DateTime.SpecifyKind(r.SoldAtUtc, DateTimeKind.Utc).ToLocalTime(), (decimal)r.Quantity, (decimal)r.UnitPrice));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Туши: локальные продажи не прочитаны ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
        var note = Tr.T($"Неполные данные: только продажи этого компьютера ({reason}).", $"Толук эмес маалымат: ушул компьютердин сатуулары гана ({reason}).",
            $"Incomplete data: only sales of this computer ({reason}).", $"Eksik veri: yalnızca bu bilgisayarın satışları ({reason}).", $"To'liq bo'lmagan ma'lumot: faqat shu kompyuterning sotuvlari ({reason}).");
        return new CarcassSalesData(map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<CarcassSale>)kv.Value, StringComparer.OrdinalIgnoreCase), false, false, note);
    }
}

/// <summary>Отчёт по тушам: статистика по каждой и признак «данные неполные».</summary>
public sealed record CarcassReport(IReadOnlyList<CarcassStat> Stats, bool Complete, string Note);

public static class CarcassReports
{
    /// <summary>Журнал + продажи → отчёт. Продажи грузятся с даты самой ранней туши.</summary>
    public static async Task<CarcassReport> BuildAsync(ICarcassStore store, ICarcassSalesSource sales, CancellationToken ct)
    {
        var docs = store.Load();
        if (docs.Count == 0)
            return new CarcassReport(Array.Empty<CarcassStat>(), true, "");
        var since = docs.Min(d => d.At);
        var ids = docs.SelectMany(d => d.Lines).Select(l => l.ProductId).Where(p => p.Length > 0).ToList();
        var data = await sales.LoadAsync(ids, since, ct).ConfigureAwait(false);
        return new CarcassReport(CarcassCalc.Analyze(docs, data.ByProduct), data.Complete, data.Note);
    }
}
