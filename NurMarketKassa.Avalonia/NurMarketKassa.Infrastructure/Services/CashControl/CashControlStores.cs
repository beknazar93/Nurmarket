using System.Text.Json;

namespace NurMarketKassa.Services;

// 2026-12-18 (ТЗ «ИИ-контроль кассы», этап 1): два маленьких локальных журнала для нормы кассира и действий владельца. Оба в той же папке, что и антифрод (%LOCALAPPDATA%\NurMarketKassa),
// оба без данных покупателей. Сервера нет — только этот ПК (этап 2 перенесёт на сервер).

/// <summary>Один день одного кассира: сколько чеков и на какую сумму (знаменатель «на 100 чеков» и «на 10 000 сом» нормы кассира).</summary>
public sealed class TallyDay
{
    /// <summary>Дата в формате yyyy-MM-dd (локальная).</summary>
    public string Day { get; set; } = "";
    public string Cashier { get; set; } = "";
    public int Receipts { get; set; }
    public double Revenue { get; set; }
}

/// <summary>Счётчик «чеки и выручка по дням и кассирам», 45 дней. Дописывается после каждой проданной оплаты в ФОНЕ (не в потоке продажи).
/// Файл <c>cashier-tally.json</c>. Суммы — итог чека, как в чеке.</summary>
public static class CashierTally
{
    public const int KeepDays = 45;
    private static readonly object Gate = new();

    public static string? PathOverride { get; set; }

    private static string FilePath => PathOverride ?? Path.Combine(AntiFraudSettingsStore.Folder, "cashier-tally.json");

    public static void Record(string? cashier, double total, DateTimeOffset at)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                AtomicFile.Update(FilePath, text => Add(text, cashier, total, at));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-контроль кассы: счётчик чеков не записан ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>Новый текст файла: прежние строки + этот чек, старше <see cref="KeepDays"/> дней убраны. Нечитаемый файл — как пустой.</summary>
    internal static string Add(string? currentText, string? cashier, double total, DateTimeOffset at)
    {
        var all = Parse(currentText);
        var day = at.LocalDateTime.ToString("yyyy-MM-dd");
        var key = FraudAnalyzer.CashierKey(cashier);
        var row = all.FirstOrDefault(d => d.Day == day && string.Equals(d.Cashier, key, StringComparison.CurrentCultureIgnoreCase));
        if (row is null)
            all.Add(row = new TallyDay { Day = day, Cashier = key });
        row.Receipts++;
        row.Revenue = Math.Round(row.Revenue + (double.IsFinite(total) ? Math.Max(0, total) : 0), 2);
        var cutoff = at.LocalDateTime.Date.AddDays(-KeepDays).ToString("yyyy-MM-dd");
        all.RemoveAll(d => string.CompareOrdinal(d.Day, cutoff) < 0);
        return JsonSerializer.Serialize(all);
    }

    private static List<TallyDay> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new();
        try { return JsonSerializer.Deserialize<List<TallyDay>>(text) ?? new(); }
        catch (JsonException) { return new(); }
    }

    public static IReadOnlyList<TallyDay> ReadAll()
    {
        try
        {
            lock (Gate)
                return File.Exists(FilePath) ? Parse(AtomicFile.ReadAllText(FilePath)) : new();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-контроль кассы: счётчик чеков не прочитан ({ex.GetType().Name}).", "WARNING");
            return [];
        }
    }
}

/// <summary>Отметка владельца «Всё в порядке» по событию (п. 3.4.2). Само событие в журнале не меняется (журнал только дописывается) — отметки лежат отдельно, <c>fraud-reviews.json</c>.</summary>
public sealed class FraudReview
{
    public string EventId { get; set; } = "";
    public string Cashier { get; set; } = "";
    public string Kind { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
}

/// <summary>Учёт ложных тревог: проверенное событие баллов не даёт; такое же событие (тот же вид, тот же кассир) в следующие 30 дней весит вдвое меньше.</summary>
public static class FraudReviewStore
{
    public const int KeepDays = 120;
    /// <summary>Сколько дней после «Всё в порядке» такое же событие того же кассира весит меньше.</summary>
    public const int SoftDays = 30;
    /// <summary>Во сколько раз легче весит такое же событие после отметки.</summary>
    public const double SoftFactor = 0.5;

    private static readonly object Gate = new();

    public static string? PathOverride { get; set; }

    public static event Action? Changed;

    private static string FilePath => PathOverride ?? Path.Combine(AntiFraudSettingsStore.Folder, "fraud-reviews.json");

    public static IReadOnlyList<FraudReview> ReadAll()
    {
        try
        {
            lock (Gate)
            {
                if (!File.Exists(FilePath))
                    return new List<FraudReview>();
                var text = AtomicFile.ReadAllText(FilePath);
                return string.IsNullOrWhiteSpace(text) ? new List<FraudReview>() : JsonSerializer.Deserialize<List<FraudReview>>(text) ?? new List<FraudReview>();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-контроль кассы: отметки «проверено» не прочитаны ({ex.GetType().Name}).", "WARNING");
            return new List<FraudReview>();
        }
    }

    /// <summary>«Всё в порядке»: отметить события проверенными. Повторная отметка того же события ничего не меняет.</summary>
    public static void MarkReviewed(IEnumerable<FraudEvent> events, DateTimeOffset? at = null)
    {
        var list = events.Where(e => !string.IsNullOrEmpty(e.Id)).ToList();
        if (list.Count == 0)
            return;
        var when = at ?? DateTimeOffset.Now;
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                AtomicFile.Update(FilePath, text =>
                {
                    var all = new List<FraudReview>();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        try { all = JsonSerializer.Deserialize<List<FraudReview>>(text) ?? new(); }
                        catch (JsonException) { /* нечитаемый файл — начинаем с пустого */ }
                    }
                    var known = new HashSet<string>(all.Select(r => r.EventId), StringComparer.Ordinal);
                    foreach (var e in list)
                        if (known.Add(e.Id))
                            all.Add(new FraudReview { EventId = e.Id, Cashier = FraudAnalyzer.CashierKey(e.Cashier), Kind = e.Kind, At = when });
                    var cutoff = when.AddDays(-KeepDays);
                    all.RemoveAll(r => r.At < cutoff);
                    return JsonSerializer.Serialize(all);
                });
            }
            PosLogger.Log($"ИИ-контроль кассы: владелец отметил «всё в порядке» — событий {list.Count}.", "SECURITY");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-контроль кассы: отметка «проверено» не записана ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            return;
        }
        try { Changed?.Invoke(); } catch { /* подписчик окна */ }
    }

    /// <summary>Множитель веса события: 0 — само проверено; <see cref="SoftFactor"/> — такое же событие того же кассира было отмечено «в порядке» не раньше чем за 30 дней до него; иначе 1.</summary>
    public static double Factor(FraudEvent e, IReadOnlyList<FraudReview> reviews)
    {
        if (reviews.Count == 0)
            return 1;
        foreach (var r in reviews)
            if (string.Equals(r.EventId, e.Id, StringComparison.Ordinal))
                return 0;
        foreach (var r in reviews)
            if (r.Kind == e.Kind && FraudAnalyzer.SameCashier(r.Cashier, e.Cashier) && e.At > r.At && e.At - r.At <= TimeSpan.FromDays(SoftDays))
                return SoftFactor;
        return 1;
    }

    /// <summary>Вес события в баллах с учётом отметок «проверено».</summary>
    public static double Weight(FraudEvent e, IReadOnlyList<FraudReview> reviews) => FraudKinds.Weight(e.Kind) * Factor(e, reviews);
}
