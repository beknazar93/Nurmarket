using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-19 (аудит 19.12, программа владельца): продажи по товарам за период с СЕРВЕРА (отчёт «Товары» — тот же, что в ABC-анализе, <see cref="AnalyticsReportData.ServerFigures"/>).
/// На ПК владельца своих продаж нет (локальная база <see cref="SoldLineItemsStore"/> пуста), поэтому «Пополнение и сроки» и «Пересчёт дня» без сервера были пустыми.
/// Порядок: в программе владельца — сервер, локальная база — запасной путь (нет связи, ответ не пришёл); в кассе — локальная база, а если она пуста — сервер.
/// Ответы сервера кэшируются на 10 минут по компании и периоду.</summary>
public static class OwnerProductSales
{
    // 2026-12-20 («Мясной отдел», М4): + закупка за единицу из отчёта «Товары» (0 — сервер не прислал), нужна для прибыли куска; остальные потребители поле не трогают.
    // 2026-12-20 (ответ Умара): + cogs — себестоимость проданного с сервера (null — нет cogs / нет права видеть закупку).
    // 2026-12-24 (аудит владельца №9, п. 3): деньги строки (выручка, закупка, себестоимость) — decimal, как в «Сводке»; количество — double.
    public sealed record Line(string ProductId, string Name, double Quantity, decimal Revenue, decimal PurchasePrice = 0m, decimal? Cogs = null);

    /// <summary>Продажи по товарам за период из серверного отчёта.</summary>
    public delegate Task<IReadOnlyList<Line>?> ServerLoader(DateTime fromLocal, DateTime toLocal, CancellationToken ct);

    private static readonly ReportCache<IReadOnlyList<Line>> Cache = new(TimeSpan.FromMinutes(10));

    /// <summary>2026-12-23 (аудит владельца №4, п. 9): F5 / «Обновить» — мимо кэша: забыть ответы сервера, следующий запрос идёт на сервер (иначе новое время на старых цифрах).</summary>
    public static void InvalidateCache() => Cache.Clear();

    /// <summary>Отчёт «Товары» сервера за [from; to] (дни включительно). null — связи нет или сервер не ответил (звать запасной путь). Пустой список — продаж за период нет.</summary>
    public static async Task<IReadOnlyList<Line>?> LoadServerAsync(ISalesApiService api, DateTime fromLocal, DateTime toLocal, CancellationToken ct)
    {
        if (OfflineModeHelper.SellLocally)
            return null;
        var key = $"{CompanyInfoService.LastCompany?.Id}|{fromLocal:yyyyMMdd}|{toLocal:yyyyMMdd}";
        if (Cache.TryGet(key, out var cached))
            return cached;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var figures = await AnalyticsReportData.ServerFigures.FetchAsync(api, fromLocal, toLocal, full: false, timeout.Token).ConfigureAwait(false);
            if (figures is null)
                return null;
            var lines = figures.Products
                .Where(p => !string.IsNullOrEmpty(p.ProductId))
                .Select(p => new Line(p.ProductId!, p.Name, p.Quantity, p.Revenue, p.PurchasePrice, p.Cogs)) // 2026-12-24 (аудит владельца №11, п. 7): деньги строки уже decimal
                .ToList();
            Cache.Set(key, lines);
            return lines;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Продажи по товарам с сервера не получены ({ex.Message}) — запасной путь: история кассы.", "WARNING");
            return null;
        }
    }

    // ── Пополнение ──

    /// <summary>Продажи за период для прогноза пополнения: сколько продано каждого товара и за сколько дней считать скорость.</summary>
    public sealed record RestockSales(IReadOnlyDictionary<string, (string Name, double Quantity)> ByProduct, double SpanDays, bool FromServer);

    /// <param name="preferServer">Программа владельца: сначала сервер, локальная база — запасной путь.</param>
    /// <param name="lookbackDays">Глубина истории (7 или 30 дней, считая сегодня).</param>
    /// <param name="local">Чтение локальной базы (фон). Исключение — как пустая история.</param>
    public static async Task<RestockSales> LoadRestockAsync(bool preferServer, int lookbackDays, DateTime todayLocal, DateTime utcNow, ServerLoader server,
        Func<DateTime, List<(string ProductId, string ProductName, double Quantity, DateTime SoldAt)>> local, CancellationToken ct)
    {
        var sinceLocal = todayLocal.Date.AddDays(-(Math.Max(1, lookbackDays) - 1));
        if (preferServer && await server(sinceLocal, todayLocal.Date, ct).ConfigureAwait(false) is { } fromServer)
            return FromServerLines(fromServer, lookbackDays);

        var localLines = ReadLocal(local, sinceLocal);
        if (localLines.Count == 0 && !preferServer && await server(sinceLocal, todayLocal.Date, ct).ConfigureAwait(false) is { } late)
            return FromServerLines(late, lookbackDays);

        var earliest = localLines.Count > 0 ? localLines.Min(l => l.SoldAt) : (DateTime?)null;
        var span = earliest.HasValue ? Math.Max(1.0, (utcNow - earliest.Value).TotalDays) : 1.0;
        var byProduct = localLines
            .GroupBy(l => l.ProductId)
            .ToDictionary(g => g.Key, g => (Name: g.First().ProductName, Quantity: g.Sum(x => x.Quantity)));
        return new RestockSales(byProduct, span, false);
    }

    private static RestockSales FromServerLines(IReadOnlyList<Line> lines, int lookbackDays)
    {
        // Сервер отдаёт итог за весь период — скорость считаем на полную глубину (у совсем нового магазина она занижена, пока история не накопится).
        var byProduct = lines
            .GroupBy(l => l.ProductId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (Name: g.First().Name, Quantity: g.Sum(x => x.Quantity)), StringComparer.OrdinalIgnoreCase);
        return new RestockSales(byProduct, Math.Max(1, lookbackDays), true);
    }

    private static List<(string ProductId, string ProductName, double Quantity, DateTime SoldAt)> ReadLocal(
        Func<DateTime, List<(string ProductId, string ProductName, double Quantity, DateTime SoldAt)>> local, DateTime sinceLocal)
    {
        try
        {
            return local(sinceLocal.ToUniversalTime());
        }
        catch (Exception ex)
        {
            // 2026-10-21 (пакет 1): локальная база не открылась — пустой прогноз с подсказкой, а не «Считаю…» навсегда.
            PosLogger.Log($"Пополнение: история продаж не прочитана: {ex.Message}", "WARNING");
            return new();
        }
    }

    // ── Классы ABC для «Пересчёта дня» ──

    /// <summary>Класс ABC по товарам за 12 недель (ключ — код товара). Сервер: по выручке отчёта «Товары» (то же правило 80/15/5, что в ABC-анализе); без сервера — по локальным продажам (<see cref="AbcXyz"/>).</summary>
    public static async Task<IReadOnlyDictionary<string, string>> LoadAbcClassesAsync(bool preferServer, DateTime todayLocal, ServerLoader server,
        Func<DateTime, List<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)>> local, CancellationToken ct)
    {
        var today = todayLocal.Date;
        var from = today.AddDays(-83);
        if (preferServer && await server(from, today, ct).ConfigureAwait(false) is { } fromServer)
            return AbcFromServer(fromServer, today);

        var classes = AbcFromLocal(local, from, today);
        if (classes.Count == 0 && !preferServer && await server(from, today, ct).ConfigureAwait(false) is { } late)
            return AbcFromServer(late, today);
        return classes;
    }

    /// <summary>Итог периода по каждому товару кладём одной датой «сегодня»: класс XYZ по неделям сервер не отдаёт, а «Пересчёту дня» нужен только ABC.</summary>
    public static IReadOnlyDictionary<string, string> AbcFromServer(IReadOnlyList<Line> lines, DateTime todayLocal) =>
        ToMap(AbcXyz.Compute(lines.Select(l => (l.ProductId, l.Name, l.Quantity, (double)l.Revenue, todayLocal.Date)), todayLocal));

    private static Dictionary<string, string> AbcFromLocal(
        Func<DateTime, List<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)>> local, DateTime from, DateTime today)
    {
        try
        {
            var lines = local(from.ToUniversalTime());
            return ToMap(AbcXyz.Compute(lines.Select(l => (l.ProductId, l.ProductName, l.Quantity, l.Quantity * l.UnitPrice, l.SoldAt.ToLocalTime())), today));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Склад: «Пересчёт дня» — ABC не посчитан ({ex.GetType().Name}); выбор без классов.", "WARNING");
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static Dictionary<string, string> ToMap(AbcXyzResult result)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in result.Items)
            map[it.Key] = it.Abc;
        return map;
    }
}
