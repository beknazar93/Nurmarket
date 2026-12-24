using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-23 (аудит №3 кассы, п. 9, Б-4): память о незавершённом изменении остатка («± Остаток», списание одного товара, пополнение при продаже — ProductActions)
/// и об акте списания из нескольких товаров (WriteOffAct) жила только в памяти 10 минут. «Провести» без ответа + перезапуск кассы — и повтор считался от уже уменьшенного
/// остатка (списание дважды). Теперь запись «акт в пути» лежит на диске (AppPaths.Local, рядом с очередями кассы) до ответа сервера по существу, срок — <see cref="Life"/>.
/// Запись другой компании не отдаётся (номер акта чужой компании сервер не найдёт). Файл общий для кассы и программы владельца — каждая операция читает его заново.
/// </summary>
public static class PendingStockActsStore
{
    /// <summary>Сколько помнить акт без ответа (повтор в течение суток проверит его на сервере и не спишет второй раз).</summary>
    public const long LifeMs = 86_400_000; // сутки
    public static readonly TimeSpan Life = TimeSpan.FromMilliseconds(LifeMs);

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Только для тестов: другой файл вместо <c>AppPaths.Local\NurMarketKassa\pending_stock_acts.json</c>.</summary>
    internal static string? FileOverride { get; set; }

    /// <summary>Только для тестов: текущая компания.</summary>
    internal static Func<string?> CompanyIdProbe { get; set; } = () => CompanyInfoService.LastCompany?.Id;

    internal static string FilePath => FileOverride ?? Path.Combine(AppPaths.Local, AppMode.DataFolderName, "pending_stock_acts.json");

    /// <summary>Изменение остатка одного товара (ProductActions).</summary>
    public sealed class ChangeDto
    {
        public string SessionId { get; set; } = "";
        public DateTime AtUtc { get; set; }
        public double BaseStock { get; set; }
        public double? Delta { get; set; }
        public double? SetTo { get; set; }
        public double? AckedCurrent { get; set; }
        public string? CompanyId { get; set; }
    }

    /// <summary>Строка акта списания (WriteOffAct).</summary>
    public sealed class WriteOffLineDto
    {
        public string ProductId { get; set; } = "";
        public double Before { get; set; }
        public double Target { get; set; }
        public double Quantity { get; set; }
        public double UnitCost { get; set; }
    }

    /// <summary>Акт списания из нескольких товаров (WriteOffAct).</summary>
    public sealed class WriteOffDto
    {
        public string SessionId { get; set; } = "";
        public DateTime AtUtc { get; set; }
        public string Signature { get; set; } = "";
        public string HistoryReason { get; set; } = "";
        public string? Actor { get; set; }
        public List<WriteOffLineDto> Lines { get; set; } = new();
        public string? CompanyId { get; set; }
    }

    private sealed class FileDto
    {
        public Dictionary<string, ChangeDto> Changes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public WriteOffDto? WriteOff { get; set; }
    }

    /// <summary>Все изменения остатка без ответа этой компании (не старше <see cref="Life"/>).</summary>
    public static Dictionary<string, ChangeDto> LoadChanges()
    {
        lock (Gate)
        {
            var file = Load();
            return new Dictionary<string, ChangeDto>(file.Changes.Where(kv => IsMine(kv.Value.CompanyId)), StringComparer.OrdinalIgnoreCase);
        }
    }

    public static void SaveChange(string productId, ChangeDto change)
    {
        lock (Gate)
        {
            var file = Load();
            change.CompanyId ??= CompanyIdProbe();
            file.Changes[productId] = change;
            Save(file);
        }
    }

    public static void RemoveChange(string productId)
    {
        lock (Gate)
        {
            var file = Load();
            if (file.Changes.Remove(productId))
                Save(file);
        }
    }

    /// <summary>Акт списания без ответа этой компании; null — нет.</summary>
    public static WriteOffDto? LoadWriteOff()
    {
        lock (Gate)
            return Load().WriteOff is { } w && IsMine(w.CompanyId) ? w : null;
    }

    public static void SaveWriteOff(WriteOffDto? writeOff)
    {
        lock (Gate)
        {
            var file = Load();
            if (writeOff is not null)
                writeOff.CompanyId ??= CompanyIdProbe();
            file.WriteOff = writeOff;
            Save(file);
        }
    }

    private static bool IsMine(string? companyId)
    {
        var current = CompanyIdProbe();
        return string.IsNullOrEmpty(companyId) || string.IsNullOrEmpty(current) || string.Equals(companyId, current, StringComparison.Ordinal);
    }

    private static FileDto Load()
    {
        try
        {
            var path = FilePath;
            if (!File.Exists(path) || AtomicFile.ReadAllText(path) is not { } text)
                return new FileDto();
            var file = JsonSerializer.Deserialize<FileDto>(text, Json) ?? new FileDto();
            file.Changes = new Dictionary<string, ChangeDto>(file.Changes ?? new(), StringComparer.OrdinalIgnoreCase);
            var now = DateTime.UtcNow;
            foreach (var key in file.Changes.Where(kv => kv.Value is null || kv.Value.SessionId.Length == 0 || now - kv.Value.AtUtc > Life).Select(kv => kv.Key).ToList())
                file.Changes.Remove(key);
            if (file.WriteOff is { } w && (w.SessionId.Length == 0 || now - w.AtUtc > Life))
                file.WriteOff = null;
            return file;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Акты остатка без ответа не прочитаны: {ex.Message}", "WARNING");
            return new FileDto();
        }
    }

    private static void Save(FileDto file)
    {
        try
        {
            var path = FilePath;
            if (file.Changes.Count == 0 && file.WriteOff is null)
            {
                if (File.Exists(path))
                    File.Delete(path);
                return;
            }
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(file, Json));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Акты остатка без ответа не записаны: {ex.Message}", "WARNING");
        }
    }
}
