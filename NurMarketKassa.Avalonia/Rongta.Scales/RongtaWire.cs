using System.Buffers.Binary;
using System.Text;

namespace Rongta.Scales;

/// <summary>Кадры протокола. Ничего не отправляет: только байты, поэтому легко проверяется тестами.
/// Старое поколение (PV1): 261 байт. Новое (PV2): 265 байт, команда D2. Сумма в конце, младший байт первым.</summary>
public static class RongtaWire
{
    public const int Port = 5001;
    public const int V1Length = 261;
    public const int V2Length = 265;
    public const int BlockLength = 256;
    /// <summary>Без этой строки в приветствии новые весы молчат на все команды.</summary>
    public const string V2Signature = "RONGTA_PV2.0";

    private static readonly byte[] ScaleKey = { 0x00, 0x00, 0x12, 0x34 };

    public static byte[] V1(byte command, uint parameter, ReadOnlySpan<byte> data)
    {
        var f = new byte[V1Length];
        f[0] = command;
        f[1] = (byte)parameter;
        f[2] = (byte)(parameter >> 8);
        data.CopyTo(f.AsSpan(3, V1Length - 5));
        return Sum(f);
    }

    public static byte[] V2(RongtaOp op, uint block, ReadOnlySpan<byte> data = default)
    {
        var f = new byte[V2Length];
        f[0] = 0xD2;
        f[1] = (byte)op;
        BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(3), block);
        data.CopyTo(f.AsSpan(7, BlockLength));
        return Sum(f);
    }

    /// <summary>Приветствие. ВНИМАНИЕ: весы сразу ставят свои часы по времени из этого кадра.</summary>
    public static byte[] Hello(DateTime now)
    {
        Span<byte> d = stackalloc byte[24];
        ScaleKey.CopyTo(d);
        int[] t = { now.Year % 100, now.Month, now.Day, now.Hour, now.Minute, now.Second };
        for (var i = 0; i < 6; i++)
            PutBcd(d.Slice(4 + i, 1), t[i]);
        Encoding.ASCII.GetBytes(V2Signature).CopyTo(d[12..]);
        return V1(0x0E, 1, d);
    }

    public static byte[] Bye(bool v2)
    {
        if (!v2)
            return V1(0x0E, 2, ScaleKey);
        var f = new byte[V2Length];
        f[0] = 0x0E;
        f[1] = 2;
        ScaleKey.CopyTo(f, 3);
        return Sum(f);
    }

    public static bool SumOk(ReadOnlySpan<byte> f)
    {
        if (f.Length < 3)
            return false;
        var s = 0;
        foreach (var b in f[..^2])
            s += b;
        return BinaryPrimitives.ReadUInt16LittleEndian(f[^2..]) == (ushort)s;
    }

    private static byte[] Sum(byte[] f)
    {
        var s = 0;
        for (var i = 0; i < f.Length - 2; i++)
            s += f[i];
        BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(f.Length - 2), (ushort)s);
        return f;
    }

    public static void PutBcd(Span<byte> to, long value)
    {
        if (value < 0)
            throw new ArgumentOutOfRangeException(nameof(value));
        for (var i = to.Length - 1; i >= 0; i--, value /= 100)
            to[i] = (byte)(value / 10 % 10 << 4 | value % 10);
        if (value != 0)
            throw new ArgumentOutOfRangeException(nameof(value), "Число не помещается в поле весов.");
    }

    /// <summary>null: в поле не цифры (пустая запись, FF).</summary>
    public static long? GetBcd(ReadOnlySpan<byte> from)
    {
        long v = 0;
        foreach (var b in from)
        {
            if (b >> 4 > 9 || (b & 15) > 9)
                return null;
            v = v * 100 + (b >> 4) * 10 + (b & 15);
        }
        return v;
    }
}

/// <summary>Разрешённые команды. Других модуль не знает и отправить не может: 0F, например, запускает перепрошивку.</summary>
public enum RongtaOp : byte
{
    ClearGoods = 0x01,
    WriteGoods = 0x02,
    WritePrices = 0x03,
    WriteKeys = 0x04,
    WriteSettings = 0x09,
    ReadGoods = 0x1A,
    ReadKeys = 0x1B,
    WriteLabel = 0x1E,
    WriteLabelImage = 0x20,
    ReadLabel = 0x22,
    ReadLabelImage = 0x24,
    ReadSettings = 0x2A,
    ReadWeight = 0x30,
}

public class RongtaException : Exception
{
    public RongtaException(string message) : base(message) { }
}

/// <summary>Весы не ответили: выключены, другой адрес, кабель.</summary>
public sealed class RongtaOfflineException : RongtaException
{
    public RongtaOfflineException(string host) : base($"Весы {host} не отвечают.") { }
}
