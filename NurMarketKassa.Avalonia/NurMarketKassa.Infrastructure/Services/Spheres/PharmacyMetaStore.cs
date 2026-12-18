using System.Collections.Concurrent;
using System.Text.Json;
using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-17 (сфера «Аптека»): данные лекарства товара (<see cref="PharmacyInfo"/>) приходят в ответе сервера (<c>attributes</c>), а колонок под них в pos_local.db нет (схему не меняем).
/// Касса запоминает их по id товара в файле <c>pharmacy-meta.json</c> — как данные запчастей (<see cref="PartMetaStore"/>): <see cref="Remember"/> зовёт разбор карточки
/// (<c>ProductCatalogMapper.TryTile</c>), файл пишется после загрузки каталога (<see cref="SaveIfDirty"/>). Источник правды — сервер: файл лишь кэш, чтобы плитки, «Рецепт» и поиск по МНН
/// работали после перезапуска и без связи. Смена сферы данные не теряет и не удаляет; в карточках других сфер ключей лекарства нет — запись пустая и в файл не попадает.
/// </summary>
public static class PharmacyMetaStore
{
    private static readonly ConcurrentDictionary<string, PharmacyInfo> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object FileGate = new();
    private static volatile bool _loaded;
    private static volatile bool _dirty;

    /// <summary>Только для проверок: другой файл вместо настоящего.</summary>
    public static string? FileOverride { get; set; }

    private static string FilePath => FileOverride ?? Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "pharmacy-meta.json");

    /// <summary>Запомнить данные лекарства из ответа API. Ответ без поля attributes (список без него) — ничего не стираем; поле есть, ключей лекарства нет, а раньше были — запись удаляется (сервер главный).</summary>
    public static void Remember(string? productId, JsonElement product)
    {
        if (string.IsNullOrWhiteSpace(productId) || product.ValueKind != JsonValueKind.Object || !product.TryGetProperty("attributes", out _))
            return;
        var id = productId.Trim();
        var info = PharmacyInfo.Parse(product);
        if (info is null)
        {
            // Быстрый выход: у товаров не-аптечных сфер ключей нет и в файле их не было — файл даже не читаем.
            if (!_loaded && !File.Exists(FilePath))
                return;
            EnsureLoaded();
            if (Known.TryRemove(id, out _))
                _dirty = true;
            return;
        }
        EnsureLoaded();
        if (Known.TryGetValue(id, out var old) && Same(old, info))
            return;
        Known[id] = info;
        _dirty = true;
    }

    /// <summary>Запомнить то, что владелец только что записал в карточку (до следующей загрузки каталога).</summary>
    public static void Set(string? productId, PharmacyInfo? info)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return;
        EnsureLoaded();
        if (info is null || info.IsEmpty)
            Known.TryRemove(productId.Trim(), out _);
        else
            Known[productId.Trim()] = info.Clone();
        _dirty = true;
    }

    public static PharmacyInfo? Get(string? productId)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return null;
        EnsureLoaded();
        return Known.TryGetValue(productId.Trim(), out var info) ? info : null;
    }

    /// <summary>Только для проверок: забыть всё (память; файл не трогает).</summary>
    public static void ResetForTests()
    {
        Known.Clear();
        _loaded = false;
        _dirty = false;
    }

    public static void SaveIfDirty()
    {
        if (!_dirty)
            return;
        try
        {
            lock (FileGate)
            {
                _dirty = false;
                var snapshot = Known.ToDictionary(kv => kv.Key, kv => kv.Value);
                if (snapshot.Count == 0 && !File.Exists(FilePath))
                    return;
                var path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                AtomicFile.WriteAllText(path, JsonSerializer.Serialize(snapshot));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Данные лекарств: не удалось сохранить на диск: {ex.Message}", "WARNING");
        }
    }

    private static bool Same(PharmacyInfo a, PharmacyInfo b) =>
        a.Inn == b.Inn && a.Form == b.Form && a.Dose == b.Dose && a.Maker == b.Maker && a.Rx == b.Rx;

    private static void EnsureLoaded()
    {
        if (_loaded)
            return;
        lock (FileGate)
        {
            if (_loaded)
                return;
            try
            {
                var path = FilePath;
                if (File.Exists(path)
                    && AtomicFile.ReadAllText(path) is { Length: > 0 } text
                    && JsonSerializer.Deserialize<Dictionary<string, PharmacyInfo>>(text) is { } stored)
                    foreach (var (id, info) in stored)
                        if (info is not null)
                            Known.TryAdd(id, info);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Повреждённый файл не роняет кассу: данные придут с сервера при ближайшей загрузке каталога.
                PosLogger.Log($"Данные лекарств: файл не прочитан ({ex.Message}) — ждём каталог с сервера.", "WARNING");
            }
            _loaded = true;
        }
    }
}
