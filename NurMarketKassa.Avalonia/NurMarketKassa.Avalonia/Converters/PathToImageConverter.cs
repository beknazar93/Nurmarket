using System;
using System.Collections.Concurrent;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace NurMarketKassa.Converters;

public class PathToImageConverter : IValueConverter
{
    private static readonly ConcurrentDictionary<string, Bitmap?> _cache = new();
    private static readonly ConcurrentDictionary<string, byte> _loggedFailures = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string rawPath && !string.IsNullOrWhiteSpace(rawPath))
        {
            // 2026-11-12: ConverterParameter=nocache — QR окна оплаты: файл QR с суммой новый на каждую сумму, кэш держал бы все картинки в памяти,
            // а замена картинки банка в настройках под тем же именем не подхватывалась бы.
            var noCache = parameter is string p && string.Equals(p, "nocache", StringComparison.OrdinalIgnoreCase);
            if (!noCache && _cache.TryGetValue(rawPath, out var cached))
                return cached;

            Bitmap? result = null;
            var failed = false;
            try
            {
                // 1. Если путь уже avares://
                if (rawPath.StartsWith("avares://"))
                {
                    result = new Bitmap(AssetLoader.Open(new Uri(rawPath)));
                }
                // 2. Если указан относительный путь к Assets
                else if (rawPath.StartsWith("Assets/") || rawPath.StartsWith("Assets\\"))
                {
                    var uri = new Uri($"avares://NurMarketKassa.Avalonia/{rawPath.Replace('\\', '/')}");
                    result = new Bitmap(AssetLoader.Open(uri));
                }
                // 3. Если это прямой путь к файлу на диске
                else if (System.IO.File.Exists(rawPath))
                {
                    result = new Bitmap(rawPath);
                }
            }
            catch (Exception ex)
            {
                result = null;
                failed = true;
                // 2026-11-27: сбой чтения картинки (рекламы экрана покупателя и др.) раньше был немым и навсегда кэшировался как «нет картинки».
                if (_loggedFailures.TryAdd(rawPath, 0))
                    NurMarketKassa.Services.PosLogger.Log($"Картинка не загружена ({System.IO.Path.GetFileName(rawPath)}): {ex.Message}", "WARNING");
            }

            // 2026-11-27: сбой чтения не кэшируем — файл мог быть временно занят или недоступен (флешка, сеть), со следующего показа попробуем снова.
            if (!noCache && !failed)
                _cache[rawPath] = result;
            return result;
        }

        return null;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotImplementedException();
}