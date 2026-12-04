using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Converters;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Main.Controls;

/// <summary>2026-12-03 (жалоба клиентов «микрофризы при вводе и поиске товара»): миниатюра плитки каталога без расшифровки на потоке интерфейса.
/// Привязка <c>Image.Source</c> через конвертер расшифровывала картинку, выпавшую из кэша (кэш — 160 штук), прямо во время смены отбора: страница из 50 фото — заметная
/// пауза посреди набора. Здесь: картинка в кэше — ставится сразу, как раньше; нет — расшифровывается в фоне и ставится, если плитка всё ещё про тот же файл.</summary>
public static class CatalogThumb
{
    public static readonly AttachedProperty<string?> PathProperty =
        AvaloniaProperty.RegisterAttached<Image, Image, string?>("Path");

    public static string? GetPath(Image image) => image.GetValue(PathProperty);

    public static void SetPath(Image image, string? value) => image.SetValue(PathProperty, value);

    // две расшифровки разом: на слабом ПК остальные ядра нужны набору и отрисовке
    private static readonly SemaphoreSlim Decoding = new(2);

    static CatalogThumb() => PathProperty.Changed.AddClassHandler<Image>((image, e) => Show(image, e.NewValue as string));

    private static void Show(Image image, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            image.Source = null;
            return;
        }

        if (AssetPathToBitmapConverter.TryPeekThumb(path, out var cached))
        {
            image.Source = cached;
            return;
        }

        image.Source = null; // прежнюю картинку (другого товара) не оставляем
        _ = DecodeAsync(image, path);
    }

    private static async Task DecodeAsync(Image image, string path)
    {
        Bitmap? bitmap = null;
        await Decoding.WaitAsync().ConfigureAwait(false);
        try
        {
            bitmap = await Task.Run(() => AssetPathToBitmapConverter.Instance.Convert(path, typeof(Bitmap), "thumb", CultureInfo.InvariantCulture) as Bitmap).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Миниатюра не расшифрована: {ex.GetType().Name}: {ex.Message}", "UI");
        }
        finally
        {
            Decoding.Release();
        }

        if (bitmap is null)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            if (string.Equals(GetPath(image), path, StringComparison.Ordinal))
                image.Source = bitmap;
        });
    }
}
