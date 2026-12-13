using System.Text.Json;
using System.Text.Json.Serialization;

namespace NurMarketKassa.Services;

/// <summary>2026-12-10: купон, ПРИЛОЖЕННЫЙ к открытому чеку (ещё не оплачен), — чтобы после перезапуска кассы скидка не осталась в чеке «бесплатно» (без списания применения).
/// Файл coupon-applied.json в локальной папке кассы; ключ — id вкладки чека. Хранится только id купона и записанная скидка (проценты или сумма), не код.</summary>
public sealed class CouponAppliedEntry
{
    [JsonPropertyName("s")] public string SessionId { get; set; } = "";
    [JsonPropertyName("c")] public string CouponId { get; set; } = "";
    /// <summary>Что записано в чек: процент или сумма скидки на чек (строка как в чеке).</summary>
    [JsonPropertyName("p")] public string? Percent { get; set; }
    [JsonPropertyName("t")] public string? Total { get; set; }
    [JsonPropertyName("a")] public long At { get; set; }
    /// <summary>2026-12-10 (аудит 10.12, дыра 2): купон проверил сервер. Код на диск НЕ пишется (его нет нигде, кроме памяти и записи очереди), поэтому после перезапуска кассы связь с таким купоном
    /// восстановить нельзя — касса снимает его скидку из чека и просит отсканировать купон заново.</summary>
    [JsonPropertyName("sv")] public bool Server { get; set; }
}

/// <summary>2026-12-11 (аудит 11.12, п. 9): файл пишет только касса этого ПК — список держится в памяти, а запись на диск идёт по очереди вне UI-потока (скан купона и смена вкладки
/// больше не ждут диск). Пока очередь записи не пуста, память — главный источник; потом память сверяется с файлом по времени изменения и размеру.</summary>
public sealed class CouponAppliedStore
{
    private const int MaxEntries = 100;
    private readonly string _path;
    private readonly object _gate = new();
    private List<CouponAppliedEntry>? _memory;
    private (DateTime Time, long Length) _stamp;
    private int _pendingWrites;
    private Task _tail = Task.CompletedTask;

    public CouponAppliedStore(string path) => _path = path;

    private static CouponAppliedStore? _default;
    private static int _exitHooked;

    public static CouponAppliedStore Default
    {
        get
        {
            var store = _default ??= new CouponAppliedStore(Path.Combine(AppPaths.KassaLocal, "coupon-applied.json"));
            if (Interlocked.Exchange(ref _exitHooked, 1) == 0)
                AppDomain.CurrentDomain.ProcessExit += (_, _) => store.Flush(TimeSpan.FromSeconds(2)); // недописанная запись — дописать при закрытии
            return store;
        }
    }

    public CouponAppliedEntry? Get(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return null;
        lock (_gate)
            return Load().FirstOrDefault(e => string.Equals(e.SessionId, sessionId, StringComparison.Ordinal));
    }

    /// <summary>2026-12-11: прочитать файл заранее (вне UI-потока), чтобы первый <see cref="Get"/> в UI-потоке взял данные из памяти.</summary>
    public void Warm()
    {
        lock (_gate)
            _ = Load();
    }

    /// <summary>Дождаться записи на диск (закрытие программы, тесты).</summary>
    public bool Flush(TimeSpan timeout)
    {
        Task tail;
        lock (_gate)
            tail = _tail;
        try { return tail.Wait(timeout); }
        catch (AggregateException) { return true; } // ошибка записи уже в журнале
    }

    public void Set(CouponAppliedEntry entry) =>
        Mutate(list =>
        {
            list.RemoveAll(e => string.Equals(e.SessionId, entry.SessionId, StringComparison.Ordinal));
            list.Add(entry);
            if (list.Count > MaxEntries)
                list.RemoveRange(0, list.Count - MaxEntries);
            return true;
        });

    public void Remove(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return;
        Mutate(list => list.RemoveAll(e => string.Equals(e.SessionId, sessionId, StringComparison.Ordinal)) > 0);
    }

    /// <summary>Оставить только вкладки, которые ещё открыты (остальные чеки закрыты или удалены).</summary>
    public void Keep(IReadOnlyCollection<string> openSessionIds) =>
        Mutate(list => list.RemoveAll(e => !openSessionIds.Contains(e.SessionId, StringComparer.Ordinal)) > 0);

    private (DateTime, long) FileStamp()
    {
        var info = new FileInfo(_path);
        return info.Exists ? (info.LastWriteTimeUtc, info.Length) : default;
    }

    /// <summary>Под <see cref="_gate"/>: память, если она свежая (идёт запись или файл не менялся), иначе — файл.</summary>
    private List<CouponAppliedEntry> Load()
    {
        try
        {
            if (_memory is not null && (_pendingWrites > 0 || FileStamp() == _stamp))
                return _memory;
            var text = File.Exists(_path) ? AtomicFile.ReadAllText(_path) : null;
            _memory = string.IsNullOrWhiteSpace(text) ? new() : JsonSerializer.Deserialize<List<CouponAppliedEntry>>(text) ?? new();
            _stamp = FileStamp();
            return _memory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            PosLogger.Log($"Купоны открытых чеков не прочитаны ({ex.GetType().Name}).", "WARNING");
            return _memory ?? new();
        }
    }

    private void Mutate(Func<List<CouponAppliedEntry>, bool> change)
    {
        lock (_gate)
        {
            var list = new List<CouponAppliedEntry>(Load());
            if (!change(list))
                return;
            _memory = list;
            _pendingWrites++;
            var json = JsonSerializer.Serialize(list);
            _tail = _tail.ContinueWith(_ => WriteSnapshot(json), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Запись снимка на диск (по очереди, вне UI-потока). Каждый снимок — полный список на момент изменения, поэтому последний записанный = последнее состояние.</summary>
    private void WriteSnapshot(string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            AtomicFile.WriteAllTextWithRetry(_path, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Купоны открытых чеков: запись не удалась ({ex.GetType().Name}).", "WARNING");
        }
        finally
        {
            lock (_gate)
            {
                _pendingWrites--;
                if (_pendingWrites == 0)
                    _stamp = FileStamp();
            }
        }
    }
}
