using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>Что лежит в данных программы владельца этого компьютера.</summary>
public enum OwnerDataState
{
    /// <summary>Ничего неотправленного и черновиков приёмки нет (или программу владельца на этом ПК не открывали).</summary>
    Clean,
    Unsent,
    Draft,
    /// <summary>Надёжно проверить нельзя: программа владельца открыта, файл не читается или повреждён.</summary>
    Unverifiable,
}

/// <summary>2026-12-04 (этап 3 «касса и программа владельца вместе»): можно ли предлагать убрать ярлык программы владельца.
/// Папка %APPDATA%\NurMarketOwner только читается: файлы открываются на чтение, база копируется во временную папку и читается там.
/// Любое сомнение — Unverifiable (тогда ничего не предлагаем).</summary>
public static class OwnerDataProbe
{
    /// <summary>Для тестов: папка данных владельца и папка кассы (общие журналы).</summary>
    public static string? OwnerRootOverride { get; set; }
    public static string? SharedRootOverride { get; set; }
    public static Func<bool>? OwnerRunningOverride { get; set; }
    /// <summary>2026-12-10: Android — запущена ли программа владельца (процесс ":owner"); не задано — «проверить нельзя».</summary>
    public static Func<bool>? AndroidOwnerRunning { get; set; }

    private static string OwnerRoot => OwnerRootOverride ?? Path.Combine(AppPaths.Roaming, AppPaths.OwnerFolderName);
    private static string SharedRoot => SharedRootOverride ?? AppPaths.KassaRoaming;

    /// <summary>Очереди неотправленного: есть хоть одна запись — Unsent.</summary>
    private static readonly string[] ListFiles =
        ["pending_debt_prepayments.json", "loyalty-queue.json", "offline_sales_pending.json", "pending_shift_closes.json", Path.Combine("data", "debt-payments-unknown.json")];

    /// <summary>Файлы, у которых «осталась только копия» или «отложенная запись» означает, что прочитать состояние надёжно нельзя.</summary>
    private static readonly string[] GuardedFiles =
        ["offline_operations.json", "pending-products.json", "pending-stock-ops.json", "cash_history.json", Path.Combine("background-receipts", "queue.json")];

    public static OwnerDataState Check()
    {
        try
        {
            if (OwnerRunning())
                return OwnerDataState.Unverifiable;
            var root = OwnerRoot;
            if (Directory.Exists(root))
            {
                if (Broken(root))
                    return OwnerDataState.Unverifiable;
                var drafts = Drafts(Path.Combine(root, "receiving-draft"));
                if (drafts != OwnerDataState.Clean)
                    return drafts;
                if (Sales(root) + SiblingTillQueue.CountOperations(root) + SiblingTillQueue.CountReceivings(root) + SiblingTillQueue.CountProducts(root) > 0
                    || StockOps(root) || CashOperations(root) || HasContent(Path.Combine(root, "pending_unknown_checkout.json"))
                    || ListFiles.Any(name => Entries(Path.Combine(root, name)) > 0))
                    return OwnerDataState.Unsent;
            }
            // общие журналы (лежат в папке кассы), записи, начатые программой владельца
            return OwnerEntries(Path.Combine(SharedRoot, "debt-payments", "debt-payments-unknown.json"), openOnly: false)
                   || OwnerEntries(Path.Combine(SharedRoot, "supplier-debts", "supplier-debts.json"), openOnly: true)
                ? OwnerDataState.Unsent
                : OwnerDataState.Clean;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Данные программы владельца не проверены ({ex.GetType().Name}: {ex.Message}) — ярлык убрать не предлагаем.", "WARNING");
            return OwnerDataState.Unverifiable;
        }
    }

    private static bool OwnerRunning()
    {
        if (OwnerRunningOverride is { } probe)
            return probe();
        // 2026-12-10: Android — программа владельца в своём процессе ":owner", замка Mutex там нет (проверяет Android-проект)
        if (OperatingSystem.IsAndroid())
            return AndroidOwnerRunning?.Invoke() ?? true;
        // замок второго запуска программы владельца (Program.Main): открытая программа может ещё не записать черновик
        if (!Mutex.TryOpenExisting(@"Local\NurMarketKassa-SingleInstance-Owner" + (AppMode.IsOwner ? "" : AppMode.InstanceSuffix), out var mutex))
            return false;
        mutex.Dispose();
        return true;
    }

    private static bool Broken(string root)
    {
        foreach (var name in GuardedFiles.Concat(ListFiles))
        {
            var path = Path.Combine(root, name);
            if (File.Exists(path + ".pending") || File.Exists(path + ".pending.old"))
                return true;
        }
        if (GuardedFiles.Any(name => !File.Exists(Path.Combine(root, name)) && File.Exists(Path.Combine(root, name) + ".bak")))
            return true;
        if (File.Exists(Path.Combine(root, "offline_operations.json.corrupt")))
            return true;
        var queue = Path.Combine(root, "background-receipts");
        return Directory.Exists(queue) && Directory.GetFiles(queue, "queue.bad-*.json").Length > 0;
    }

    private static OwnerDataState Drafts(string dir)
    {
        if (!Directory.Exists(dir))
            return OwnerDataState.Clean;
        foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".pending", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".pending.old", StringComparison.OrdinalIgnoreCase)
                || (file.EndsWith(".json.bak", StringComparison.OrdinalIgnoreCase) && !File.Exists(file[..^4])))
                return OwnerDataState.Unverifiable;
            if (!file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;
            if (ReceivingDraftStore.TryParse(Read(file), out _) is not { } draft)
                return OwnerDataState.Unverifiable;
            if (ReceivingDraftStore.IsMeaningful(draft))
                return OwnerDataState.Draft;
        }
        return OwnerDataState.Clean;
    }

    /// <summary>Неотправленные чеки в базе: читаем копию, чтобы SQLite ничего не создал в папке владельца.</summary>
    private static int Sales(string root)
    {
        var db = Path.Combine(root, "data", "pos_local.db");
        if (!File.Exists(db))
            return 0;
        var temp = Path.Combine(Path.GetTempPath(), "nurcrm-owner-check-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(temp, "data"));
            File.Copy(db, Path.Combine(temp, "data", "pos_local.db"));
            if (File.Exists(db + "-wal"))
                File.Copy(db + "-wal", Path.Combine(temp, "data", "pos_local.db-wal"));
            return SiblingTillQueue.CountSales(temp);
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* временная копия — уберёт система */ }
        }
    }

    private static bool StockOps(string root)
    {
        var file = Path.Combine(root, "pending-stock-ops.json");
        return File.Exists(file)
               && (JsonSerializer.Deserialize<List<StockOpJob>>(Read(file)) ?? throw new JsonException("null")).Any(j => j.Status != StockOpStatus.Done);
    }

    /// <summary>Внесения и изъятия, ещё не записанные на сервер (без ServerFlowId).</summary>
    private static bool CashOperations(string root)
    {
        var file = Path.Combine(root, "cash_history.json");
        if (!File.Exists(file))
            return false;
        using var doc = JsonDocument.Parse(Read(file));
        return doc.RootElement.EnumerateArray().Any(o => string.IsNullOrEmpty(Str(o, "ServerFlowId")));
    }

    private static bool HasContent(string file) => File.Exists(file) && Read(file).Trim() is { Length: > 0 } text && text is not ("{}" or "null");

    /// <summary>Записей в файле-списке (массив, или объект с массивами / словарь записей).</summary>
    private static int Entries(string file)
    {
        if (!File.Exists(file))
            return 0;
        using var doc = JsonDocument.Parse(Read(file));
        var root = doc.RootElement;
        return root.ValueKind switch
        {
            JsonValueKind.Array => root.GetArrayLength(),
            JsonValueKind.Object => root.EnumerateObject().Sum(p => p.Value.ValueKind switch
            {
                JsonValueKind.Array => p.Value.GetArrayLength(),
                JsonValueKind.Object => 1,
                _ => 0,
            }),
            _ => 0,
        };
    }

    private static bool OwnerEntries(string file, bool openOnly)
    {
        if (!File.Exists(file))
            return false;
        using var doc = JsonDocument.Parse(Read(file));
        return Objects(doc.RootElement).Any(o => string.Equals(Str(o, "Program"), "owner", StringComparison.OrdinalIgnoreCase)
                                                 && (!openOnly || Str(o, "Status") is "pending" or "failed"));
    }

    private static IEnumerable<JsonElement> Objects(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            yield return element;
            foreach (var p in element.EnumerateObject())
                foreach (var inner in Objects(p.Value))
                    yield return inner;
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray())
                foreach (var inner in Objects(item))
                    yield return inner;
    }

    private static string? Str(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var p in element.EnumerateObject())
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                    return p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
        return null;
    }

    private static string Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
