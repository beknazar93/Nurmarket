using System;
using System.Collections.Generic;
using ZXing;
using ZXing.Common;

namespace NurMarketKassa.Services;

/// <summary>2026-12-12 (владелец: «веб- и встроенная камера как сканер штрихкодов и QR-кодов» для Windows): разбор одного кадра камеры.
/// Кадр приходит уже серым (яркость, 1 байт на пиксель) — его готовит страница сканера в окне (canvas, ≤ 800 px). Распознаёт ZXing без интернета:
/// EAN-13/8, UPC-A/E, Code 128, Code 39, ITF, QR, DataMatrix; TryHarder; кадр как есть, затем повёрнутый на 90° (линейному штрихкоду ориентация важна)
/// и, если не вышло, с инвертированными цветами. Правило «два кадра подряд» для линейных кодов — то же, что у Android-сканера
/// (2026-10-04: «1726000161518» вместо «4700000161515» — смазанный кадр иногда даёт соседний верный по контрольной цифре код).
/// Один экземпляр на один сеанс сканирования; вызывать из одного потока за раз.</summary>
public sealed class CameraBarcodeDecoder
{
    /// <summary>Что прочитано: текст и вид кода.</summary>
    public readonly record struct Hit(string Text, BarcodeFormat Format);

    /// <summary>Сколько одинаковых результатов подряд нужно линейному коду (QR и DataMatrix с коррекцией ошибок — сразу).</summary>
    public const int LinearConfirmations = 2;

    private static readonly TimeSpan ConfirmWindow = TimeSpan.FromSeconds(1.5);

    private readonly BarcodeReaderGeneric _reader = new()
    {
        AutoRotate = false,
        Options = new DecodingOptions
        {
            TryHarder = true,
            PossibleFormats = new List<BarcodeFormat>
            {
                BarcodeFormat.EAN_13, BarcodeFormat.EAN_8, BarcodeFormat.UPC_A, BarcodeFormat.UPC_E,
                BarcodeFormat.CODE_128, BarcodeFormat.CODE_39, BarcodeFormat.ITF, BarcodeFormat.QR_CODE, BarcodeFormat.DATA_MATRIX,
            },
        },
    };

    private byte[]? _rotated;
    private string? _candidate;
    private int _candidateHits;
    private DateTime _candidateAtUtc;

    /// <summary>Распознать кадр яркости <paramref name="luma"/> (строка за строкой, width×height байт). null — кода нет.</summary>
    public Hit? Decode(byte[] luma, int width, int height)
    {
        if (luma is null || width < 16 || height < 16 || luma.Length < width * height)
            return null;
        try
        {
            var hit = Try(luma, width, height);
            if (hit is not null)
                return hit;
            // Штрихкод, лежащий вдоль кадра по вертикали.
            var rotated = Rotate(luma, width, height);
            hit = Try(rotated, height, width);
            if (hit is not null)
                return hit;
            // Светлый код на тёмном фоне (редкость, поэтому не на каждом кадре): яркость переворачиваем сами — TryInverted у ZXing для этого источника кадра не срабатывает (проверено тестом).
            if (_frame++ % 3 != 0)
                return null;
            var inverted = Invert(luma, width * height);
            return Try(inverted, width, height) ?? Try(Rotate(inverted, width, height), height, width);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Камера-сканер: кадр не разобран ({ex.GetType().Name}).", "WARNING");
            return null;
        }
    }

    private Hit? Try(byte[] luma, int width, int height)
    {
        var result = _reader.Decode(new PlanarYUVLuminanceSource(luma, width, height, 0, 0, width, height, false));
        return result is not null && !string.IsNullOrWhiteSpace(result.Text) ? new Hit(result.Text.Trim(), result.BarcodeFormat) : null;
    }

    /// <summary>Засчитать результат: QR и DataMatrix — сразу, линейные коды — со второго одинакового кадра подряд (в пределах 1,5 с).</summary>
    public bool Confirm(Hit hit, DateTime? nowUtc = null)
    {
        if (hit.Format is BarcodeFormat.QR_CODE or BarcodeFormat.DATA_MATRIX)
            return true;
        var now = nowUtc ?? DateTime.UtcNow;
        if (string.Equals(hit.Text, _candidate, StringComparison.Ordinal) && now - _candidateAtUtc < ConfirmWindow)
            _candidateHits++;
        else
        {
            if (_candidate is not null && !string.Equals(hit.Text, _candidate, StringComparison.Ordinal))
                PosLogger.Log("Камера-сканер: кадры разошлись — ждём совпадения.", "CART");
            _candidate = hit.Text;
            _candidateHits = 1;
        }
        _candidateAtUtc = now;
        return _candidateHits >= LinearConfirmations;
    }

    private byte[]? _inverted;
    private int _frame;

    private byte[] Invert(byte[] src, int size)
    {
        var dst = _inverted is { } buffer && buffer.Length == size ? buffer : (_inverted = new byte[size]);
        for (var i = 0; i < size; i++)
            dst[i] = (byte)(255 - src[i]);
        return dst;
    }

    /// <summary>Яркость, повёрнутая на 90° по часовой; буфер один на сеанс (кадры разбираются по одному).</summary>
    private byte[] Rotate(byte[] src, int width, int height)
    {
        var size = width * height;
        var dst = _rotated is { } buffer && buffer.Length == size ? buffer : (_rotated = new byte[size]);
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
                dst[x * height + (height - 1 - y)] = src[row + x];
        }
        return dst;
    }

    /// <summary>Цвет кадра (RGBA, 4 байта на пиксель) → яркость, как считает страница сканера: (77 R + 150 G + 29 B) / 256.</summary>
    public static byte[] ToLuma(byte[] rgba, int width, int height)
    {
        var luma = new byte[width * height];
        for (int i = 0, p = 0; i < luma.Length; i++, p += 4)
            luma[i] = (byte)((rgba[p] * 77 + rgba[p + 1] * 150 + rgba[p + 2] * 29) >> 8);
        return luma;
    }
}
