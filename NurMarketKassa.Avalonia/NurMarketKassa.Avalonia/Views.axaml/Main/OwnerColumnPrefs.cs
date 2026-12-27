using System.Text.Json;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-25 (сравнение с UMAG, п. 1: «настройка колонок запоминается»): скрытые владельцем колонки списков — файл owner-columns.json
/// рядом с настройками (AppPaths.Roaming). Ключ таблицы → ключи скрытых колонок; ключи колонок постоянные (не надписи), поэтому смена языка выбор не сбрасывает.
/// Нет файла или он испорчен — показываются все колонки, как раньше.</summary>
public static class OwnerColumnPrefs
{
    private static readonly Dictionary<string, HashSet<string>> _hidden = new(StringComparer.Ordinal);
    private static string? _loadedPath;

    /// <summary>Стенд проверки: свой файл вместо %APPDATA%\…\owner-columns.json (до первого обращения).</summary>
    public static string? FileOverride { get; set; }

    private static string SharedFile => FileOverride ?? Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "owner-columns.json");

    // 2026-12-28: выбор колонок — свой у каждой компании (ключ данных аккаунта), а не общий на компьютер
    private static string FilePath
    {
        get
        {
            var key = UserPreferences.Instance.LastDataAccountKey ?? "";
            if (key.Length == 0)
                return SharedFile;
            var safe = string.Concat(key.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_'));
            return Path.Combine(Path.GetDirectoryName(SharedFile)!, Path.GetFileNameWithoutExtension(SharedFile) + "-" + safe + ".json");
        }
    }

    private static void EnsureLoaded()
    {
        var path = FilePath;
        if (string.Equals(_loadedPath, path, StringComparison.Ordinal))
            return;
        _loadedPath = path;
        _hidden.Clear(); // сменилась компания — выбор прежней не переносим
        try
        {
            // 2026-12-28: прежний общий файл один раз переезжает к первой компании как начальное значение
            if (path != SharedFile && !File.Exists(path) && File.Exists(SharedFile))
                File.Move(SharedFile, path);
            if (!File.Exists(FilePath))
                return;
            using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return;
            foreach (var table in doc.RootElement.EnumerateObject())
            {
                if (table.Value.ValueKind != JsonValueKind.Array)
                    continue;
                var set = new HashSet<string>(StringComparer.Ordinal);
                foreach (var key in table.Value.EnumerateArray())
                    if (key.ValueKind == JsonValueKind.String && key.GetString() is { Length: > 0 } k)
                        set.Add(k);
                if (set.Count > 0)
                    _hidden[table.Name] = set;
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Колонки списков: файл не прочитан ({ex.GetType().Name}) — показываю все.", "WARNING");
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var map = _hidden.Where(p => p.Value.Count > 0).ToDictionary(p => p.Key, p => p.Value.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(map));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Колонки списков: выбор не записан ({ex.GetType().Name}).", "WARNING");
        }
    }

    public static bool IsHidden(string table, string column)
    {
        EnsureLoaded();
        return _hidden.TryGetValue(table, out var set) && set.Contains(column);
    }

    public static void SetHidden(string table, string column, bool hidden)
    {
        EnsureLoaded();
        if (!_hidden.TryGetValue(table, out var set))
            _hidden[table] = set = new HashSet<string>(StringComparer.Ordinal);
        if (hidden ? !set.Add(column) : !set.Remove(column))
            return;
        Save();
    }

    /// <summary>«Показать все» — выбор таблицы стирается.</summary>
    public static void Reset(string table)
    {
        EnsureLoaded();
        if (_hidden.Remove(table))
            Save();
    }

    // 2026-12-26 (живая проверка владельца: «Показать все не работает»): колонки, которые владелец ЯВНО включил галочкой или «Показать все», —
    // главнее автоскрытия окна (узкая таблица «Склада» сама прячет «Код / штрихкод»). Хранятся в том же файле под ключом «таблица!shown».
    private static string ShownTable(string table) => table + "!shown";

    public static bool IsForcedShown(string table, string column) => IsHidden(ShownTable(table), column);

    public static void SetForcedShown(string table, string column, bool shown) => SetHidden(ShownTable(table), column, shown);

    /// <summary>Для проверок: забыть прочитанное, следующее обращение прочитает файл заново.</summary>
    public static void ResetForTests()
    {
        _hidden.Clear();
        _loadedPath = null;
    }
}
