using System.Collections.Generic;
using ZXing;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-01 (Xprinter XP-A160H печатал текст вместо QR): QR на ленте — растр «ESC *» (режим 33) после «ESC 3 24». Читатель разбирает такие полосы в потоке ESC/POS
/// обратно в картинку и расшифровывает её ZXing — как телефон покупателя.</summary>
internal static class EscPosQrReader
{
    internal static readonly byte[] QrStart = { 0x1B, 0x33, 0x18 };
    internal static readonly byte[] NativeQr = { 0x1D, 0x28, 0x6B };
    internal static readonly byte[] EscStar33 = { 0x1B, 0x2A, 0x21 };

    internal sealed record Picture(int Width, int Bands, string? Text);

    internal static int IndexOf(byte[] hay, byte[] needle, int from = 0)
    {
        for (var i = from; i <= hay.Length - needle.Length; i++)
            if (hay.AsSpan(i, needle.Length).SequenceEqual(needle))
                return i;
        return -1;
    }

    internal static int Count(byte[] hay, byte[] needle)
    {
        var n = 0;
        for (var i = IndexOf(hay, needle); i >= 0; i = IndexOf(hay, needle, i + needle.Length))
            n++;
        return n;
    }

    /// <summary>Все QR в потоке по порядку: ширина полосы, число полос и расшифрованный текст (null — не читается).</summary>
    internal static List<Picture> Read(byte[] payload)
    {
        var list = new List<Picture>();
        for (var at = IndexOf(payload, QrStart); at >= 0; at = IndexOf(payload, QrStart, at + 3))
        {
            var i = at + 3;
            var columns = new List<byte[]>();
            var width = 0;
            while (i + 5 <= payload.Length && payload.AsSpan(i, 3).SequenceEqual(EscStar33))
            {
                width = payload[i + 3] + payload[i + 4] * 256;
                var data = payload.AsSpan(i + 5, width * 3).ToArray();
                columns.Add(data);
                i += 5 + width * 3;
                if (i < payload.Length && payload[i] == 0x0A)
                    i++;
            }
            var height = columns.Count * 24;
            var gray = new byte[width * height];
            for (var b = 0; b < columns.Count; b++)
                for (var y = 0; y < 24; y++)
                    for (var x = 0; x < width; x++)
                    {
                        var black = (columns[b][x * 3 + y / 8] >> (7 - y % 8) & 1) == 1;
                        gray[(b * 24 + y) * width + x] = black ? (byte)0 : (byte)255;
                    }
            var reader = new BarcodeReaderGeneric { Options = new ZXing.Common.DecodingOptions { TryHarder = true, PossibleFormats = new[] { BarcodeFormat.QR_CODE } } };
            var text = width == 0 ? null : reader.Decode(new RGBLuminanceSource(gray, width, height, RGBLuminanceSource.BitmapFormat.Gray8))?.Text;
            list.Add(new Picture(width, columns.Count, text));
        }
        return list;
    }
}
