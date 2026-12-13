using System.Collections.Concurrent;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using NurMarketKassa.Core.Application;

namespace NurMarketKassa.AvaloniaHost.Converters;

/// <summary>
/// Resolves pack://, avares://, file names and absolute paths to <see cref="Bitmap"/>.
/// </summary>
public sealed class AssetPathToBitmapConverter : IValueConverter
{
    public static readonly AssetPathToBitmapConverter Instance = new();

    private const string AvaloniaAssetsRoot = "avares://NurMarketKassa.Avalonia/Assets/";

    /// <summary>ConverterParameter="thumb" (2026-09-07, оптимизация для слабых ПК): файлы в
    /// product_thumbs — это полноразмерные фото с сайта по 400–700 КБ (WebP 1000+ px), а
    /// показываются они в 36–180 px. new Bitmap(path) декодировал их целиком в UI-потоке
    /// (по 10–20 МБ RGBA на каждый, десятки штук на странице каталога — заметный фриз при первом
    /// показе и сотни МБ памяти). С параметром "thumb" картинка декодируется сразу в ширину
    /// 320 px. Обои кассы и фон настроек параметр не передают и грузятся в полном размере.</summary>
    private const string ThumbParameter = "thumb";
    private const int ThumbDecodeWidth = 320;

    // Catalog resyncs rebuild product tile view-models every ~45s, which re-triggers
    // this converter for every visible tile with the same path — caching avoids
    // re-decoding the same file from disk on every resync (a real freeze on weak CPUs/disks).
    private static readonly ConcurrentDictionary<string, Bitmap?> _cache = new();

    /// <summary>2026-12-03 (микрофризы поиска): готовая миниатюра из кэша без расшифровки; false — её там нет (см. CatalogThumb).</summary>
    public static bool TryPeekThumb(string path, out Bitmap? bitmap)
    {
        if (!_cache.TryGetValue(path + "|" + ThumbParameter, out bitmap))
            return false;
        TouchThumb(path + "|" + ThumbParameter);
        return true;
    }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || string.IsNullOrWhiteSpace(path))
            return null;

        var thumb = parameter is string mode
            && string.Equals(mode, ThumbParameter, StringComparison.OrdinalIgnoreCase);
        var cacheKey = thumb ? path + "|" + ThumbParameter : path;

        if (_cache.TryGetValue(cacheKey, out var cached))
        {
            if (thumb)
                TouchThumb(cacheKey);
            else if (IsDiskFile(path))
                TouchFull(cacheKey);
            return cached;
        }

        Bitmap? result = null;
        try
        {
            if (TryLoadFromFileSystem(path, thumb, out var fileBitmap))
            {
                result = fileBitmap;
            }
            else
            {
                foreach (var candidate in EnumerateAssetCandidates(path))
                {
                    if (TryLoadFromAvares(candidate, out var assetBitmap))
                    {
                        result = assetBitmap;
                        break;
                    }
                }
            }
        }
        catch
        {
            result = null;
        }

        // 2026-11-06 (аудит №4/№5, Л4-13): «файла пока нет» не запоминаем навсегда — файл мог ещё скачиваться/появиться позже.
        if (result is null && IsDiskFile(path) && !File.Exists(path))
            return null;

        AddNativePressure(result);
        _cache[cacheKey] = result;
        if (thumb)
            TouchThumb(cacheKey);
        else if (IsDiskFile(path))
            TouchFull(cacheKey);
        return result;
    }

    private static bool IsDiskFile(string path) =>
        !path.StartsWith("avares://", StringComparison.OrdinalIgnoreCase)
        && !path.StartsWith("pack://", StringComparison.OrdinalIgnoreCase)
        && Path.IsPathRooted(path);

    // 2026-11-06 (Л4-13): полноразмерные картинки с диска (обои, фон, выбранные файлы) раньше жили в кэше до выхода без предела — каждая по десятки МБ.
    // Теперь в кэше последние 16; вытесненная пересоздаётся при следующем показе (ту, что на экране, держит сам элемент). Значки приложения (avares://) — без предела.
    // 2026-11-06 (В16, память): предел и по сумме байтов пикселей — 16 картинок 4K — это 530 МБ родной памяти; теперь не больше 96 МБ (самая свежая остаётся всегда).
    private const int MaxFullImages = 16;
    private const long MaxFullBytes = 96L * 1024 * 1024;
    private static readonly ByteBudgetLru FullLru = new(MaxFullImages, MaxFullBytes);

    private static void TouchFull(string key)
    {
        lock (ThumbGate)
        {
            foreach (var evicted in FullLru.Touch(key, CachedBytes(key)))
                _cache.TryRemove(evicted, out _);
        }
    }

    /// <summary>Байты пикселей картинки, лежащей в кэше под ключом (ширина × высота × 4); 0 — нет или не измерить.</summary>
    private static long CachedBytes(string key)
    {
        try
        {
            return _cache.TryGetValue(key, out var bmp) && bmp is not null
                ? (long)bmp.PixelSize.Width * bmp.PixelSize.Height * 4
                : 0;
        }
        catch
        {
            return 0;
        }
    }

    // 2026-10-20 (живой аудит кассы, К15: память кассы 496 → 1009 МБ за 75 минут): миниатюры товаров копились в кэше без
    // предела — каждая декодированная (≈0,4 МБ пикселей вне управляемой кучи) жила до конца работы, и листание каталога
    // в несколько тысяч товаров съедало сотни МБ. Теперь в кэше — последние MaxThumbs миниатюр (несколько страниц
    // каталога); вытесненная не освобождается принудительно (её ещё может показывать плитка) — её соберёт сборщик мусора,
    // когда плитка её отпустит. Обои, фон и значки (без «thumb») — как раньше, без предела.
    // 2026-10-30 (оптимизация кассы, Б5): 240 → 160 (≈ 3 страницы по 50 плиток; нативная память кэша ~98 → ~65 МБ). Ширину декодирования (320 px) не трогаем —
    // на экране с масштабом 200 % карточка 180 px требует 360 px, уменьшение дало бы мыло.
    // 2026-11-06 (В16, память): плюс предел по сумме байтов — 48 МБ (≈120 миниатюр 320×320). Узкое высокое старое фото, расшифрованное в ширину 320 px, весит до 1,3 МБ,
    // и 160 штук по счётчику были бы 200 МБ; теперь вытесняются раньше. Обычные готовые миниатюры (.t320., ≤ 320 px по длинной стороне) — до 0,4 МБ.
    private const int MaxThumbs = 160;
    private const long MaxThumbBytes = 48L * 1024 * 1024;
    private static readonly ByteBudgetLru ThumbLru = new(MaxThumbs, MaxThumbBytes);
    private static readonly object ThumbGate = new();

    private static void TouchThumb(string key)
    {
        lock (ThumbGate)
        {
            foreach (var evicted in ThumbLru.Touch(key, CachedBytes(key)))
                _cache.TryRemove(evicted, out _);
        }
    }

    /// <summary>2026-12-10 (цель: касса на аппаратах с 1–2 ГБ — Sunmi T2 Mini): предел кэша миниатюр по объёму ОЗУ (Android, AndroidMemoryTuning). Только сужает предел по умолчанию; лишнее уйдёт при следующем показе плитки.</summary>
    public static void ConfigureThumbBudget(int maxCount, long maxBytes)
    {
        lock (ThumbGate)
            ThumbLru.Reconfigure(Math.Min(MaxThumbs, maxCount), Math.Min(MaxThumbBytes, maxBytes));
    }

    /// <summary>Сколько миниатюр и байтов пикселей сейчас в кэше — для журнала «ПАМЯТЬ» и тестов.</summary>
    public static (int Count, long Bytes) ThumbCacheStats()
    {
        lock (ThumbGate)
            return (ThumbLru.Count, ThumbLru.TotalBytes);
    }

    /// <summary>2026-11-06: В4 А4-18 — системе не хватает памяти: оставить в кэше только <paramref name="keep"/> последних миниатюр,
    /// остальные забыть (показываемые плитки держат свои Bitmap сами; недостающие декодируются заново при прокрутке).</summary>
    public static void TrimThumbs(int keep)
    {
        lock (ThumbGate)
        {
            foreach (var evicted in ThumbLru.Trim(Math.Max(0, keep)))
                _cache.TryRemove(evicted, out _);
        }
    }

    // 2026-10-23 (живой аудит, круг 6: Склад растёт на 6–8 МБ Private за открытие; стенд p10-leak): пиксели миниатюры лежат в
    // родной памяти Skia (≈0,3 МБ), а управляемый объект Bitmap крошечный — сборщик мусора не видит давления и не запускает
    // сборку второго поколения, так что вытесненные из кэша миниатюры висели сотнями МБ (стенд: 750 МБ за 8 проходов по 300
    // товаров, после GC.Collect — 100). Сообщаем сборщику размер пикселей; снимается, когда Bitmap собран (финализатор метки).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Bitmap, NativePressure> PressureTokens = new();

    private sealed class NativePressure
    {
        private readonly long _bytes;
        public NativePressure(long bytes) { _bytes = bytes; GC.AddMemoryPressure(bytes); }
        ~NativePressure() => GC.RemoveMemoryPressure(_bytes);
    }

    private static void AddNativePressure(Bitmap? bitmap)
    {
        if (bitmap is null)
            return;
        try
        {
            var bytes = (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;
            if (bytes > 0)
                PressureTokens.Add(bitmap, new NativePressure(bytes));
        }
        catch
        {
            // давление памяти — только подсказка сборщику; ошибка не должна ломать показ картинки
        }
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static bool TryLoadFromFileSystem(string path, bool thumb, out Bitmap? bitmap)
    {
        bitmap = null;

        if (path.StartsWith("avares://", StringComparison.OrdinalIgnoreCase))
            return false;

        if (path.StartsWith("pack://", StringComparison.OrdinalIgnoreCase))
            return false;

        var filePath = path;
        if (!Path.IsPathRooted(filePath) && File.Exists(Path.Combine(AppContext.BaseDirectory, filePath)))
            filePath = Path.Combine(AppContext.BaseDirectory, filePath);

        if (!File.Exists(filePath))
            return false;

        if (thumb)
        {
            using var stream = File.OpenRead(filePath);
            // 2026-11-05 (аудит скорости, п. 15): готовая миниатюра (<sha>.t320.webp, длинная сторона ≤ 320 px) уже нужного размера — берём как есть,
            // иначе узкое высокое фото растягивалось бы до ширины 320 px (лишняя память). Старые оригиналы по-прежнему ужимаются при расшифровке.
            bitmap = Path.GetFileName(filePath).Contains(".t320.", StringComparison.OrdinalIgnoreCase)
                ? new Bitmap(stream)
                : Bitmap.DecodeToWidth(stream, ThumbDecodeWidth);
            return true;
        }

        bitmap = new Bitmap(filePath);
        return true;
    }

    private static IEnumerable<string> EnumerateAssetCandidates(string path)
    {
        if (path.StartsWith("avares://", StringComparison.OrdinalIgnoreCase))
        {
            yield return path;
            yield break;
        }

        if (path.StartsWith("pack://", StringComparison.OrdinalIgnoreCase))
        {
            var fileName = ExtractFileName(path);
            if (!string.IsNullOrEmpty(fileName))
                yield return AvaloniaAssetsRoot + fileName;
            yield break;
        }

        if (path.Contains('/'))
        {
            var fileName = ExtractFileName(path);
            if (!string.IsNullOrEmpty(fileName))
                yield return AvaloniaAssetsRoot + fileName;
        }

        yield return AvaloniaAssetsRoot + path.TrimStart('/');
    }

    private static string? ExtractFileName(string path)
    {
        var normalized = path.Replace('\\', '/');
        var lastSlash = normalized.LastIndexOf('/');
        return lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized;
    }

    private static bool TryLoadFromAvares(string uriString, out Bitmap? bitmap)
    {
        bitmap = null;

        if (!Uri.TryCreate(uriString, UriKind.Absolute, out var uri))
            return false;

        if (!AssetLoader.Exists(uri))
            return false;

        using var stream = AssetLoader.Open(uri);
        bitmap = new Bitmap(stream);
        return true;
    }
}
