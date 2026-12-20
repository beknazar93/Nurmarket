using System.Buffers.Binary;
using System.Text;

namespace Rongta.Scales;

/// <summary>Товар на весах.</summary>
public sealed record RongtaItem
{
    public required string Name { get; init; }
    /// <summary>Код LF, 1..999999. По нему весы находят товар, по нему же сверяем запись.</summary>
    public required int Lf { get; init; }
    /// <summary>Код, который попадёт в штрихкод.</summary>
    public long Code { get; init; }
    public decimal Price { get; init; }
    /// <summary>7 = ШК с весом: отдел 2 цифры, код 5, вес 5. Проверено печатью на RLS1100C.</summary>
    public int BarcodeType { get; init; } = 7;
    /// <summary>4 = килограмм.</summary>
    public int Unit { get; init; } = 4;
    public int Department { get; init; } = 21;
    public int ShelfLifeDays { get; init; }
    /// <summary>Запись, как она лежала на весах. Нужна, чтобы не затереть поля, смысла которых мы не знаем.</summary>
    public byte[]? Raw { get; init; }

    internal const int V2Length = 124;
    private const int NameLength = 36;
    internal static readonly Encoding Cp1251 = GetCp1251(); // 2026-12-19: internal — им же пользуется RongtaText

    private static Encoding GetCp1251()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1251);
    }

    /// <summary>Кыргызских букв в памяти весов нет, меняем на похожие. 2026-12-19: так же турецкие (ş ğ ı İ ç ö ü) и узбекские (o‘ g‘) — см. RongtaText.</summary>
    private static byte[] NameBytes(string name)
    {
        var t = RongtaText.ForScale(name.Trim());
        var b = new byte[NameLength];
        b.AsSpan().Fill(0x20);
        var s = Cp1251.GetBytes(t);
        s.AsSpan(0, Math.Min(s.Length, NameLength)).CopyTo(b);
        return b;
    }

    private static string NameText(ReadOnlySpan<byte> b) => Cp1251.GetString(b).TrimEnd(' ', '\0');

    internal byte[] ToV2()
    {
        if (string.IsNullOrWhiteSpace(Name))
            throw new RongtaException($"У товара с кодом {Lf} нет названия.");
        if (Lf is < 1 or > 999999)
            throw new RongtaException($"Код товара «{Name}» должен быть от 1 до 999999.");
        if (Price is < 0 or >= 1_000_000)
            throw new RongtaException($"Проверьте цену товара «{Name}».");
        var same = Raw is { Length: V2Length };
        var r = same ? (byte[])Raw!.Clone() : new byte[V2Length];
        if (!same || NameText(r.AsSpan(0, NameLength)) != RongtaText.ForScale(Name.Trim())) // 2026-12-19: сравниваем с тем, что напечатают весы (замена букв)
            NameBytes(Name).CopyTo(r, 0);
        if (!same)
        {
            r.AsSpan(NameLength, NameLength).Fill(0x20);
            r[80] = (byte)(BarcodeType & 0x7F);
            RongtaWire.PutBcd(r.AsSpan(86, 1), Department);
        }
        RongtaWire.PutBcd(r.AsSpan(72, 3), Lf);
        RongtaWire.PutBcd(r.AsSpan(75, 5), Code == 0 ? Lf : Code);
        RongtaWire.PutBcd(r.AsSpan(81, 4), PriceUnits(Price));
        r[85] = (byte)(r[85] & 0xF0 | Unit & 0x0F);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(90), (ushort)Math.Clamp(ShelfLifeDays, 0, 999));
        return r;
    }

    internal static long PriceUnits(decimal price) => (long)decimal.Round(price * 100, 0, MidpointRounding.AwayFromZero);

    internal static RongtaItem? FromV2(ReadOnlySpan<byte> r) => r[0] is 0 or 0xFF || RongtaWire.GetBcd(r.Slice(72, 3)) is not { } lf ? null : new RongtaItem
    {
        Name = NameText(r[..NameLength]),
        Lf = (int)lf,
        Code = RongtaWire.GetBcd(r.Slice(75, 5)) ?? 0,
        BarcodeType = r[80] & 0x7F,
        Price = (RongtaWire.GetBcd(r.Slice(81, 4)) ?? 0) / 100m,
        Unit = r[85] & 0x0F,
        Department = (int)(RongtaWire.GetBcd(r.Slice(86, 1)) ?? 0),
        ShelfLifeDays = BinaryPrimitives.ReadUInt16LittleEndian(r.Slice(90, 2)),
        Raw = r[..V2Length].ToArray(),
    };

    internal static RongtaItem? FromV1(ReadOnlySpan<byte> r) => r[0] is 0 or 0xFF || RongtaWire.GetBcd(r.Slice(36, 3)) is not { } lf ? null : new RongtaItem
    {
        Name = NameText(r[..NameLength]),
        Lf = (int)lf,
        Code = RongtaWire.GetBcd(r.Slice(59, 5)) ?? 0,
        Department = (int)(RongtaWire.GetBcd(r.Slice(41, 1)) ?? 0),
        BarcodeType = r[42],
        Price = (RongtaWire.GetBcd(r.Slice(43, 4)) ?? 0) / 100m,
        Unit = r[47] & 0x0F,
        ShelfLifeDays = r[48],
    };
}
