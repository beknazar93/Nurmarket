using NurMarketKassa.Services;
using SkiaSharp;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-01 (1.18.0, страницы функций Маркетплейса): общий код генератора кадров настоящих окон для Assets/marketplace/&lt;папка&gt;/slide-N[.ky|.uz].webp.
/// Включается ТОЛЬКО переменной NURMARKET_MP_SHOTS=1 (без неё все тесты-генераторы сразу выходят — обычный прогон ничего не пишет в Assets).
/// NURMARKET_MP_ONLY=папка1,папка2 — снять только указанные функции (имя папки, напр. scales, module_carcass_yield); NURMARKET_MP_OUT — другая папка вместо Assets/marketplace.
/// Данные — только вымышленные (поддельный сервер, демо-товары); настоящие данные магазина в кадры не попадают. Кадр 1280×720, светлая тема, WebP ≈40 КБ, не больше <see cref="MaxFrameBytes"/>.
/// Языки — ru (без суффикса), ky, uz; для en/tr страница берёт русский кадр. Запуск: tools/qa/test-safe.ps1 -Phase ui -Filter "FullyQualifiedName~MarketplaceShots" (с NURMARKET_MP_SHOTS=1).</summary>
public static class MarketplaceShots
{
    public static bool On => Environment.GetEnvironmentVariable("NURMARKET_MP_SHOTS") == "1";

    private static readonly string[] Only = (Environment.GetEnvironmentVariable("NURMARKET_MP_ONLY") ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Снимается ли эта функция (папка медиа) в текущем запуске.</summary>
    public static bool Want(string folder) => On && (Only.Length == 0 || Only.Contains(folder));

    public static readonly AppLanguage[] Langs = [AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek];

    public const int Width = 1280, Height = 720;

    /// <summary>Потолок размера одного кадра (тест размера папки проверяет то же число).</summary>
    public const int MaxFrameBytes = 80 * 1024;

    public static string Suffix(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => ".ky", AppLanguage.Uzbek => ".uz", AppLanguage.English => ".en", AppLanguage.Turkish => ".tr", _ => "" };

    /// <summary>Папка Assets/marketplace в исходниках (поиск вверх от папки тестов — как у KbShots).</summary>
    public static string Root
    {
        get
        {
            if (Environment.GetEnvironmentVariable("NURMARKET_MP_OUT") is { Length: > 0 } custom)
                return Directory.CreateDirectory(custom).FullName;
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            {
                var candidate = Path.Combine(d.FullName, "NurMarketKassa.Avalonia", "Assets", "marketplace");
                if (Directory.Exists(candidate))
                    return candidate;
            }
            throw new DirectoryNotFoundException("Папка Assets/marketplace не найдена выше " + AppContext.BaseDirectory);
        }
    }

    /// <summary>Снятые кадры: «папка/slide-N» → число сохранённых файлов (для отчёта в консоль).</summary>
    public static readonly Dictionary<string, int> Done = new();

    /// <summary>WebP: качество подбирается так, чтобы файл не вышел за потолок; кадр приводится к 1280×720 (если окно снято в другом размере).</summary>
    public static byte[] EncodeWebp(SKBitmap bmp, int quality = 80)
    {
        var source = bmp;
        SKBitmap? scaled = null;
        if (bmp.Width != Width || bmp.Height != Height)
        {
            scaled = bmp.Resize(new SKImageInfo(Width, Height), SKFilterQuality.High) ?? bmp;
            source = scaled;
        }
        try
        {
            using var image = SKImage.FromBitmap(source);
            for (var q = quality; ; q -= 5)
            {
                using var data = image.Encode(SKEncodedImageFormat.Webp, q);
                if (data.Size <= MaxFrameBytes || q <= 50)
                    return data.ToArray();
            }
        }
        finally
        {
            scaled?.Dispose();
        }
    }

    /// <summary>Сохранить кадр N функции <paramref name="folder"/> на языке <paramref name="lang"/> (ru — без суффикса).</summary>
    public static void Save(SKBitmap bmp, string folder, int number, AppLanguage lang)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Root, folder)).FullName;
        File.WriteAllBytes(Path.Combine(dir, "slide-" + number + Suffix(lang) + ".webp"), EncodeWebp(bmp));
        // NURMARKET_MP_PREVIEW=папка — дополнительно PNG для просмотра глазами (в Assets не попадает).
        if (Environment.GetEnvironmentVariable("NURMARKET_MP_PREVIEW") is { Length: > 0 } preview)
        {
            var pdir = Directory.CreateDirectory(Path.Combine(preview, folder)).FullName;
            using var img = SKImage.FromBitmap(bmp);
            using var png = img.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(pdir, "slide-" + number + Suffix(lang) + ".png"), png.ToArray());
        }
        var key = folder + "/slide-" + number;
        Done[key] = Done.GetValueOrDefault(key) + 1;
    }
}
