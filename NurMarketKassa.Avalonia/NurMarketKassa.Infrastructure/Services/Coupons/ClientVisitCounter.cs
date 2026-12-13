using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-10: сколько чеков у клиента за последние дни (посещаемость для <see cref="ClientVisitStatus"/>). Сервер посещаемость пока не считает, поэтому касса берёт
/// продажи клиента (<see cref="ISalesApiService.PosSalesByClientAsync"/>, до 3 страниц по 50, новые первыми) и считает сама. Ответ запоминается на 10 минут.</summary>
public static class ClientVisitCounter
{
    private static readonly ConcurrentDictionary<string, (DateTimeOffset At, int Count)> Cache = new(StringComparer.Ordinal);
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);

    /// <summary>Считает продажи за последние <paramref name="days"/> дней. Отменённые и возвращённые (по полю status) не считаются; строка без даты — тоже.</summary>
    public static int CountReceipts(IEnumerable<JsonElement> sales, DateTimeOffset now, int days)
    {
        var from = now.AddDays(-Math.Max(1, days));
        var count = 0;
        foreach (var sale in sales)
        {
            if (sale.ValueKind != JsonValueKind.Object)
                continue;
            if (sale.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String
                && st.GetString()?.Trim().ToLowerInvariant() is "cancelled" or "canceled" or "returned" or "refunded" or "deleted")
                continue;
            if (!sale.TryGetProperty("created_at", out var at) || at.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(at.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
                continue;
            if (when >= from && when <= now.AddDays(1))
                count++;
        }
        return count;
    }

    /// <summary>Число чеков клиента за период; null — не удалось узнать (нет связи, отказ сервера): статус по расчёту не показывается, ручная отметка работает.</summary>
    public static async Task<int?> CountAsync(ISalesApiService? api, string? clientId, int days, CancellationToken ct = default)
    {
        if (api is null || string.IsNullOrWhiteSpace(clientId))
            return null;
        var key = clientId.Trim() + "|" + days.ToString(CultureInfo.InvariantCulture);
        if (Cache.TryGetValue(key, out var cached) && DateTimeOffset.UtcNow - cached.At < CacheFor)
            return cached.Count;
        try
        {
            var sales = await api.PosSalesByClientAsync(clientId.Trim(), 3, ct).ConfigureAwait(false);
            var count = CountReceipts(sales, DateTimeOffset.UtcNow, days);
            Cache[key] = (DateTimeOffset.UtcNow, count);
            return count;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            PosLogger.Log($"Посещаемость клиента: чеки не получены ({ex.GetType().Name}).", "WARNING");
            return null;
        }
    }

    /// <summary>Итоговый статус клиента: ручная отметка или расчёт по чекам. Нет данных и нет отметки — <see cref="VisitLevel.None"/>.</summary>
    public static async Task<(VisitLevel Level, int? Receipts, bool Manual)> StatusAsync(ISalesApiService? api, string? clientId, CancellationToken ct = default)
    {
        var settings = ClientVisitStatus.Current;
        var manual = !string.IsNullOrWhiteSpace(clientId) && settings.Manual.ContainsKey(clientId.Trim());
        var receipts = await CountAsync(api, clientId, settings.Days, ct).ConfigureAwait(false);
        return (ClientVisitStatus.Resolve(clientId, receipts ?? 0, settings), receipts, manual);
    }

    /// <summary>Сбросить память (после ручной отметки или в тестах).</summary>
    public static void ResetCache() => Cache.Clear();
}
