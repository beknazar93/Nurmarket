using System.Buffers.Binary;
using System.IO.Compression;

namespace Rongta.Scales;

/// <summary>Что весы подставляют сами при печати. Номер = место поля в разметке этикетки.</summary>
public enum RongtaField
{
    Barcode = 0, Name = 1, PricePerKg = 2, Weight = 3, Total = 4, BestBefore = 5, PackedOn = 6, Code = 9, PackedAt = 15,
}

/// <param name="Font">Номер шрифта весов. 0 мелкий, 2 обычный, 3 огромные цифры (только цифры и запятая).</param>
public readonly record struct RongtaLabelField(RongtaField Field, int X, int Y, int Font);

/// <summary>Этикетка: неподвижная картинка (1 = чёрная точка) плюс поля. 8 точек = 1 мм.</summary>
public sealed class RongtaLabel
{
    /// <summary>Картинка всегда шириной 448 точек, даже если бумага уже.</summary>
    public const int Stride = 56;
    public const int MinWidth = 200, MaxWidth = 448, MinHeight = 160, MaxHeight = 480;

    private const int FieldCount = 31;
    private const int TailBlocks = 4;
    private static readonly byte[] DefaultMeta = Convert.FromHexString(
        "06c0014001000000016800e70000006e0100000f00020100010a009d000201d0010d005c0002010101f10079000301a0013d01510002010101af005100020101"
        + "00000000000001010000000000000101000000000000010100000000000001010000000000000102000000000000010100000000000001010000000000000101"
        + "00000000000001010000000000000101000000000000010100000000000001010000000000000101000000000000010100000000000001010000000000000101"
        + "00000000000001010000000000000101000000000000010100000000000001010000000000000101000000000000010100000000000001010000000000000101");
    private static readonly byte[] DefaultTail = Unzip("eNpbuImBgZGRYcSCf/8YGB2dnP/9G8FhMApGLgAAhJYGFg==");

    public RongtaLabel(int width, int height, byte[] image, IReadOnlyList<RongtaLabelField> fields)
    {
        if (width is < MinWidth or > MaxWidth || height is < MinHeight or > MaxHeight)
            throw new RongtaException("Такой размер этикетки весы не поймут.");
        if (image.Length != height * Stride)
            throw new RongtaException("Картинка этикетки неполная.");
        if (fields.Any(f => f.X < 0 || f.Y < 0 || f.X >= width || f.Y >= height || f.Font is < 0 or > 17 || (int)f.Field is < 0 or > 21)
            || fields.Select(f => f.Field).Distinct().Count() != fields.Count)
            throw new RongtaException("Часть этикетки вышла за край или повторяется.");
        Width = width;
        Height = height;
        Image = image;
        Fields = fields;
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Image { get; }
    public IReadOnlyList<RongtaLabelField> Fields { get; }

    internal static int BlockCount(int height) => (height * Stride + RongtaWire.BlockLength - 1) / RongtaWire.BlockLength + TailBlocks;

    internal static int HeightOf(ReadOnlySpan<byte> meta) => BinaryPrimitives.ReadUInt16LittleEndian(meta[3..]);

    internal (byte[] Meta, byte[] Body) ToBlocks()
    {
        var m = new byte[RongtaWire.BlockLength];
        DefaultMeta.CopyTo(m, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(m.AsSpan(1), (ushort)Width);
        BinaryPrimitives.WriteUInt16LittleEndian(m.AsSpan(3), (ushort)Height);
        for (var i = 0; i < FieldCount; i++)
            m[8 + i * 8] = 0;
        foreach (var f in Fields)
        {
            var r = m.AsSpan(8 + (int)f.Field * 8, 8);
            r[0] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(r[1..], (ushort)f.X);
            BinaryPrimitives.WriteUInt16LittleEndian(r[3..], (ushort)f.Y);
            if (f.Field != RongtaField.Barcode)
                r[5] = (byte)f.Font;
        }
        var body = new byte[BlockCount(Height) * RongtaWire.BlockLength];
        Image.CopyTo(body, 0);
        DefaultTail.CopyTo(body, body.Length - TailBlocks * RongtaWire.BlockLength);
        return (m, body);
    }

    internal static RongtaLabel FromBlocks(ReadOnlySpan<byte> m, byte[] body)
    {
        var fields = new List<RongtaLabelField>();
        for (var i = 0; i < 22; i++)
        {
            var r = m.Slice(8 + i * 8, 8);
            if (r[0] == 1)
                fields.Add(new RongtaLabelField((RongtaField)i, BinaryPrimitives.ReadUInt16LittleEndian(r[1..]), BinaryPrimitives.ReadUInt16LittleEndian(r[3..]), r[5]));
        }
        var h = HeightOf(m);
        return new RongtaLabel(BinaryPrimitives.ReadUInt16LittleEndian(m[1..]), h, body[..(h * Stride)], fields);
    }

    private static byte[] Unzip(string b64)
    {
        using var z = new ZLibStream(new MemoryStream(Convert.FromBase64String(b64)), CompressionMode.Decompress);
        using var o = new MemoryStream();
        z.CopyTo(o);
        return o.ToArray();
    }
}
