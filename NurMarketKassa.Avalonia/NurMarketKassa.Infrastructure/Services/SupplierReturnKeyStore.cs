using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-23 (аудит №3 кассы, п. 4, Б-3): ключ повтора (Idempotency-Key) возврата поставщику жил только в окне. Таймаут, возврат дошёл, кассу перезапустили и оформили снова —
/// уходил новый ключ: товар списывался дважды, долг поставщику уменьшался дважды. Теперь ключ на диске (AppPaths.Local, как ключи создания туш) ДО отправки и снимается только
/// после ответа сервера по существу (успех или деловой отказ). Ответ не дошёл (обрыв, таймаут, 5xx, 409 «ещё выполняется») — ключ остаётся: тот же состав после перезапуска
/// уйдёт тем же ключом, и сервер вернёт прежний возврат. Срок — 7 суток (как Idempotency-Key на сервере). Подпись включает поставщика — ключи разных компаний не смешиваются.
/// </summary>
public static class SupplierReturnKeyStore
{
    private static readonly object Gate = new();
    private static readonly TimeSpan Life = TimeSpan.FromDays(7);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Только для тестов: другой файл вместо <c>AppPaths.Local\NurMarketKassa\pending_supplier_returns.json</c>.</summary>
    internal static string? FileOverride { get; set; }

    /// <summary>Только для тестов: подмена часов.</summary>
    internal static Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    internal static string FilePath => FileOverride ?? Path.Combine(AppPaths.Local, AppMode.DataFolderName, "pending_supplier_returns.json");

    public sealed class Entry
    {
        public string Signature { get; set; } = "";
        public string Key { get; set; } = "";
        public DateTime AtUtc { get; set; }
    }

    /// <summary>Ключ для возврата с этой подписью: прежний, если прошлая попытка того же возврата осталась без ответа (в том числе до перезапуска), иначе новый.
    /// Ключ записывается на диск до отправки; не записался — всё равно возвращается (окно хранит его в памяти, как раньше), ошибка — в журнал.</summary>
    public static string Get(string signature)
    {
        lock (Gate)
        {
            var all = Load();
            if (all.FirstOrDefault(e => string.Equals(e.Signature, signature, StringComparison.Ordinal)) is { } prior)
            {
                PosLogger.Log("Возврат поставщику: найден ключ прошлой попытки без ответа — повтор тем же ключом.", "INFO");
                return prior.Key;
            }
            var key = Guid.NewGuid().ToString();
            all.Add(new Entry { Signature = signature, Key = key, AtUtc = UtcNow() });
            Save(all);
            return key;
        }
    }

    /// <summary>Сервер провёл возврат — ключ больше не нужен.</summary>
    public static void OnSuccess(string signature) => Remove(signature);

    /// <summary>true — исход неизвестен, ключ оставлен на диске для повтора; false — деловой отказ, ключ снят (следующая попытка — новый ключ).</summary>
    public static bool OnError(string signature, Exception ex)
    {
        if (PendingIdempotencyKey.IsOutcomeUnknown(ex))
            return true;
        Remove(signature);
        return false;
    }

    /// <summary>Есть ли попытка этого возврата без ответа (для подсказки кассиру).</summary>
    public static bool HasUnanswered(string signature)
    {
        lock (Gate)
            return Load().Any(e => string.Equals(e.Signature, signature, StringComparison.Ordinal));
    }

    private static void Remove(string signature)
    {
        lock (Gate)
        {
            var all = Load();
            if (all.RemoveAll(e => string.Equals(e.Signature, signature, StringComparison.Ordinal)) > 0)
                Save(all);
        }
    }

    private static List<Entry> Load()
    {
        try
        {
            var path = FilePath;
            if (!File.Exists(path) || AtomicFile.ReadAllText(path) is not { } text)
                return new List<Entry>();
            var all = JsonSerializer.Deserialize<List<Entry>>(text, Json) ?? new List<Entry>();
            var now = UtcNow();
            all.RemoveAll(e => e.Key.Length == 0 || e.Signature.Length == 0 || now - e.AtUtc > Life);
            return all;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Ключи возвратов поставщику без ответа не прочитаны: {ex.Message}", "WARNING");
            return new List<Entry>();
        }
    }

    private static void Save(List<Entry> all)
    {
        try
        {
            var path = FilePath;
            if (all.Count == 0)
            {
                if (File.Exists(path))
                    File.Delete(path);
                return;
            }
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(all, Json));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Ключи возвратов поставщику без ответа не записаны: {ex.Message}", "WARNING");
        }
    }
}
