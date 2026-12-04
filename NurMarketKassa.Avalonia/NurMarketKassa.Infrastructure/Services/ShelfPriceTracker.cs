using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Models.Pos;

#nullable enable

namespace NurMarketKassa.Services;

/// <summary>2026-12-03 (задача владельца «Ценники на полки», отбор «Изменились цены»): с какой ценой у товара напечатан ценник — файл shelf-tag-prices.json в папке данных
/// (данные компании). Первое обращение запоминает нынешние цены как напечатанные; дальше «изменились» — товары, у которых цена (или скидка) стала другой. Новые товары
/// запоминаются молча. Ничего на сервер не отправляет.</summary>
public static class ShelfPriceTracker
{
    public const string FileName = "shelf-tag-prices.json";

    private sealed class Data
    {
        public Dictionary<string, string> Prices { get; set; } = new(StringComparer.Ordinal);
    }

    private static readonly object Gate = new();

    /// <summary>Другой путь файла — для тестов.</summary>
    public static string? PathOverride { get; set; }

    public static string FilePath => PathOverride ?? Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, FileName);

    public static bool HasBaseline => File.Exists(FilePath);

    /// <summary>Что считается ценой на ценнике: число цены и скидка. null — цены нет или это услуга.</summary>
    public static string? KeyOf(CatalogProductTileVm p)
    {
        if (p.IsService || BarcodePrintCatalog.ParsePrice(p.PriceLine) is not { } price)
            return null;
        var key = price.Value.ToString("0.####", CultureInfo.InvariantCulture);
        return p.HasDiscount && p.DiscountPercent > 0 ? key + "|" + p.DiscountPercent.ToString("0.##", CultureInfo.InvariantCulture) : key;
    }

    /// <summary>Товары, у которых цена не та, что на напечатанном ценнике.</summary>
    public static List<CatalogProductTileVm> Changed(IReadOnlyList<CatalogProductTileVm> catalog)
    {
        var result = new List<CatalogProductTileVm>();
        lock (Gate)
        {
            if (catalog.Count == 0 || Load() is not { } data)
                return result;
            var added = false;
            foreach (var p in catalog)
            {
                if (KeyOf(p) is not { } key)
                    continue;
                if (!data.Prices.TryGetValue(p.Id, out var printed))
                {
                    data.Prices[p.Id] = key;
                    added = true;
                }
                else if (!string.Equals(printed, key, StringComparison.Ordinal))
                    result.Add(p);
            }
            if (added || !HasBaseline)
                Save(data);
        }
        return result;
    }

    /// <summary>Ценники этих товаров напечатаны (или отмечены как напечатанные) с нынешней ценой.</summary>
    public static void MarkPrinted(IEnumerable<CatalogProductTileVm> products)
    {
        lock (Gate)
        {
            if (Load() is not { } data)
                return;
            var changed = false;
            foreach (var p in products)
            {
                if (KeyOf(p) is not { } key || data.Prices.TryGetValue(p.Id, out var was) && was == key)
                    continue;
                data.Prices[p.Id] = key;
                changed = true;
            }
            if (changed)
                Save(data);
        }
    }

    /// <summary>null — файл есть, но не читается: тогда его не трогаем (запомненные цены не теряются).</summary>
    private static Data? Load()
    {
        var path = FilePath;
        if (!File.Exists(path))
            return new Data();
        try
        {
            return JsonSerializer.Deserialize<Data>(AtomicFile.ReadWithRetry(path)) is { Prices: not null } data ? data : new Data();
        }
        catch (JsonException ex)
        {
            PosLogger.Log($"Ценники на полки: файл цен повреждён, начинаем заново ({ex.Message}).", "WARNING");
            return new Data();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Ценники на полки: файл цен не прочитан ({ex.Message}).", "WARNING");
            return null;
        }
    }

    private static void Save(Data data)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            AtomicFile.WriteAllTextWithRetry(FilePath, JsonSerializer.Serialize(data));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Ценники на полки: файл цен не сохранён ({ex.Message}).", "WARNING");
        }
    }
}
