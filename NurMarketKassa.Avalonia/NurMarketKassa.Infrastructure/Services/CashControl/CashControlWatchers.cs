using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NurMarketKassa.Services;

// 2026-12-18 (ТЗ «ИИ-контроль кассы», п. 3.1): правила, которым нужна память между событиями (повторы за неделю, серия смен подряд) и чистая проверка рабочего времени.
// Всё считается в фоне после продажи, не в потоке продажи; данные покупателей не хранятся — только хэш клиента.

public static class CashControlRules
{
    /// <summary>true — момент вне рабочих часов магазина. Рабочие часы с <paramref name="fromHour"/> до <paramref name="toHour"/> (через полночь тоже); одинаковые часы — правило выключено.</summary>
    public static bool IsOffHours(DateTime now, int fromHour, int toHour)
    {
        if (fromHour == toHour)
            return false;
        var h = now.Hour + now.Minute / 60.0;
        var working = fromHour < toHour ? h >= fromHour && h < toHour : h >= fromHour || h < toHour;
        return !working;
    }

    /// <summary>Короткий нестираемый ключ клиента для группировки (хэш, имя и телефон не сохраняются).</summary>
    public static string ClientKey(string clientId) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clientId.Trim())))[..10];
}

/// <summary>Скидки и бонусы одному и тому же клиенту у одного кассира за 7 дней: больше N — событие <see cref="FraudKinds.SameClientDiscount"/>.</summary>
public static class ClientDiscountWatch
{
    public sealed class Hit
    {
        public string Cashier { get; set; } = "";
        public string Key { get; set; } = "";
        public DateTimeOffset At { get; set; }
        public string? SaleId { get; set; }
        public double Amount { get; set; }
    }

    private static readonly object Gate = new();

    public static string? PathOverride { get; set; }

    private static string FilePath => PathOverride ?? Path.Combine(AntiFraudSettingsStore.Folder, "client-discount-watch.json");

    /// <summary>Записать скидку этому клиенту; вернуть событие, если за 7 дней их стало больше <paramref name="threshold"/>. Ошибка файла — null (продажу не трогаем).</summary>
    public static FraudEvent? Note(string? cashier, string clientId, string? saleId, double amount, DateTimeOffset at, int threshold)
    {
        try
        {
            FraudEvent? result = null;
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                AtomicFile.Update(FilePath, text =>
                {
                    var all = Parse(text);
                    var next = Evaluate(all, new Hit { Cashier = FraudAnalyzer.CashierKey(cashier), Key = CashControlRules.ClientKey(clientId), At = at, SaleId = saleId, Amount = amount }, threshold, at, out result);
                    return JsonSerializer.Serialize(next);
                });
            }
            return result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-контроль кассы: скидки одному клиенту не записаны ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            return null;
        }
    }

    /// <summary>Чистое правило: прежние записи + новая; события нет, пока скидок за 7 дней не больше порога. Id события — одно на неделю (повтор не плодит сообщений).</summary>
    internal static List<Hit> Evaluate(List<Hit> all, Hit add, int threshold, DateTimeOffset now, out FraudEvent? ev)
    {
        all.Add(add);
        all.RemoveAll(h => h.At < now.AddDays(-8));
        var mine = all.Where(h => h.Key == add.Key && string.Equals(h.Cashier, add.Cashier, StringComparison.CurrentCultureIgnoreCase) && h.At >= now.AddDays(-7)).ToList();
        ev = null;
        if (mine.Count > threshold)
        {
            var week = ISOWeek.GetWeekOfYear(now.LocalDateTime) + "-" + ISOWeek.GetYear(now.LocalDateTime);
            ev = new FraudEvent
            {
                Id = $"scd|{add.Cashier.ToUpperInvariant()}|{add.Key}|{week}",
                At = now, Kind = FraudKinds.SameClientDiscount, Cashier = add.Cashier, Value = mine.Count, Amount = Math.Round(mine.Sum(h => h.Amount), 2),
                GroupKey = add.Key, SaleIds = mine.Select(h => h.SaleId).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).Distinct().ToList(),
            };
        }
        return all;
    }

    private static List<Hit> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new();
        try { return JsonSerializer.Deserialize<List<Hit>>(text) ?? new(); }
        catch (JsonException) { return new(); }
    }
}

/// <summary>Серия смен подряд, где наличные не сошлись (расхождение по модулю не меньше порога). Хранится одно число и номер последней смены.</summary>
public static class CashMismatchStreak
{
    private sealed class State
    {
        public int Streak { get; set; }
        public string? LastShiftId { get; set; }
    }

    private static readonly object Gate = new();

    public static string? PathOverride { get; set; }

    private static string FilePath => PathOverride ?? Path.Combine(AntiFraudSettingsStore.Folder, "cash-mismatch-streak.json");

    /// <summary>Смена закрыта: <paramref name="mismatch"/> — расхождение достигло порога. Возвращает текущую серию (0 — смена сошлась). Повтор по той же смене серию не увеличивает.</summary>
    public static int Note(string shiftId, bool mismatch)
    {
        lock (Gate)
        {
            try
            {
                State st = new();
                if (File.Exists(FilePath) && AtomicFile.ReadAllText(FilePath) is { Length: > 0 } text)
                {
                    try { st = JsonSerializer.Deserialize<State>(text) ?? new(); }
                    catch (JsonException) { st = new(); }
                }
                if (st.LastShiftId == shiftId)
                    return st.Streak;
                st.Streak = mismatch ? st.Streak + 1 : 0;
                st.LastShiftId = shiftId;
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(st));
                return st.Streak;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"ИИ-контроль кассы: серия смен не записана ({ex.GetType().Name}: {ex.Message}).", "WARNING");
                return 0;
            }
        }
    }
}
