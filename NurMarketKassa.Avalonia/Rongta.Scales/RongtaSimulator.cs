using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Rongta.Scales;

/// <summary>Учебные весы на этом компьютере. Говорят по настоящему протоколу, поэтому экран можно делать и проверять без весов.</summary>
public sealed class RongtaSimulator : IDisposable
{
    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<(byte Op, uint Block), byte[]> _memory = new();
    private readonly Random _random = new(1);
    private int _goods;

    public RongtaSimulator(RongtaGeneration generation = RongtaGeneration.V2)
    {
        Generation = generation;
        _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        Address = (IPEndPoint)_socket.LocalEndPoint!;
        _memory[(0x2A, 0)] = DefaultSettings();
        _ = Task.Run(RunAsync);
    }

    public RongtaGeneration Generation { get; }
    public IPEndPoint Address { get; }
    public decimal WeightKg { get; set; } = 0.375m;
    /// <summary>Доля потерянных ответов, 0..1: проверить повторы.</summary>
    public double Loss { get; set; }
    /// <summary>Сколько кадров пришло.</summary>
    public int Frames { get; private set; }

    /// <summary>Положить товары сразу в память, без обмена.</summary>
    public void Fill(IReadOnlyList<RongtaItem> items)
    {
        var n = 0;
        foreach (var pair in items.Chunk(2))
        {
            var b = Enumerable.Repeat((byte)0xFF, RongtaWire.BlockLength).ToArray();
            for (var i = 0; i < pair.Length; i++)
                pair[i].ToV2().CopyTo(b, i * RongtaItem.V2Length);
            _memory[(0x1A, (uint)n++)] = b;
        }
        _goods = n;
    }

    private static byte[] DefaultSettings()
    {
        var b = new byte[RongtaSettings.Length];
        foreach (var s in RongtaSettings.All)
            b[s.Offset] = (byte)(s.Kind == RongtaSettingKind.Choice ? s.Options[0].Value : s.Min);
        b[0x09] = 9;
        b[0x06] = 3;
        return b;
    }

    private async Task RunAsync()
    {
        var buffer = new byte[2048];
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var r = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), _stop.Token).ConfigureAwait(false);
                Frames++;
                var reply = Generation == RongtaGeneration.V1 ? AnswerV1(buffer.AsSpan(0, r.ReceivedBytes)) : AnswerV2(buffer.AsSpan(0, r.ReceivedBytes));
                if (reply is not null && _random.NextDouble() >= Loss)
                    await _socket.SendToAsync(reply, SocketFlags.None, r.RemoteEndPoint, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // выключили
        }
    }

    private static byte[] Ack() => new byte[] { 0x02 };

    private static byte[] Hello()
    {
        var r = new byte[259];
        r[0] = 0x0E;
        r[1] = 1;
        Encoding.ASCII.GetBytes(RongtaWire.V2Signature).CopyTo(r, 3);
        return r;
    }

    private byte[]? AnswerV1(ReadOnlySpan<byte> f)
    {
        if (f.Length != RongtaWire.V1Length || !RongtaWire.SumOk(f) || f[0] != 0x0E)
            return null;
        if (f[1] != 3)
            return Ack();
        var block = (uint)(f[3] | f[4] << 8 | f[5] << 16);
        var r = new byte[259];
        r.AsSpan().Fill(0xFF);
        r[0] = 0x0E;
        r[1] = 3;
        r[2] = 0;
        if (block == 0xFFF)
            Encoding.ASCII.GetBytes("LB1.00").CopyTo(r, 3);
        if (block == 0x800000)
        {
            var g = r.AsSpan(3, 64);
            g.Clear();
            g[..36].Fill(0x20);
            Encoding.ASCII.GetBytes("Apple").CopyTo(g);
            RongtaWire.PutBcd(g.Slice(36, 3), 5);
            RongtaWire.PutBcd(g.Slice(41, 1), 21);
            g[42] = 7;
            RongtaWire.PutBcd(g.Slice(43, 4), 9950);
            g[47] = 4;
            RongtaWire.PutBcd(g.Slice(59, 5), 5);
        }
        return r;
    }

    private byte[]? AnswerV2(ReadOnlySpan<byte> f)
    {
        if (!RongtaWire.SumOk(f))
            return null;
        if (f[0] == 0x0E)
            return f[1] == 1 ? Hello() : f[1] == 2 ? Ack() : null;
        if (f.Length != RongtaWire.V2Length || f[0] != 0xD2)
            return null;
        var block = BinaryPrimitives.ReadUInt32LittleEndian(f[3..]);
        var data = f.Slice(7, RongtaWire.BlockLength);
        switch ((RongtaOp)f[1])
        {
            case RongtaOp.ClearGoods:
                for (uint i = 0; i < _goods; i++)
                    _memory.Remove((0x1A, i));
                _goods = 0;
                return Ack();
            case RongtaOp.WriteGoods:
                _goods = Math.Max(_goods, (int)block + 1);
                return Put(0x1A, block, data);
            case RongtaOp.WriteKeys:
                return Put(0x1B, block, data);
            case RongtaOp.WriteLabel:
                return Put(0x22, block, data);
            case RongtaOp.WriteLabelImage:
                return Put(0x24, block, data);
            case RongtaOp.WriteSettings:
                Put(0x2A, 0, data);
                _memory[(0x2A, 0)][0x06] = 3; // темноту настоящие весы тоже не меняют
                return Ack();
            case RongtaOp.WritePrices:
                Prices(data);
                return Ack();
            case RongtaOp.ReadWeight:
                var t = new string(WeightKg.ToString("0000.000", System.Globalization.CultureInfo.InvariantCulture).Reverse().ToArray());
                return Reply(f, Encoding.ASCII.GetBytes("{Wei S=" + t + "}"), 0);
            case RongtaOp.ReadKeys:
                return Reply(f, Get(0x1B, block), 0);
            default:
                return Reply(f, Get(f[1], block), 0xFF);
        }
    }

    private byte[]? Get(byte op, uint block) => _memory.TryGetValue((op, block), out var b) ? b : null;

    private byte[] Put(byte op, uint block, ReadOnlySpan<byte> data)
    {
        _memory[(op, block)] = data.ToArray();
        return Ack();
    }

    private void Prices(ReadOnlySpan<byte> data)
    {
        for (var i = 0; i + 7 <= data.Length; i += 7)
        {
            var lf = data.Slice(i, 3);
            if (lf.IndexOfAnyExcept((byte)0) < 0)
                return;
            for (uint n = 0; n < _goods; n++)
                foreach (var at in new[] { 0, RongtaItem.V2Length })
                    if (_memory[(0x1A, n)].AsSpan(at + 72, 3).SequenceEqual(lf))
                        data.Slice(i + 3, 4).CopyTo(_memory[(0x1A, n)].AsSpan(at + 81));
        }
    }

    private static byte[] Reply(ReadOnlySpan<byte> request, byte[]? data, byte empty)
    {
        var r = new byte[263];
        request[..7].CopyTo(r);
        if (data is null)
            r.AsSpan(7).Fill(empty);
        else
            data.CopyTo(r, 7);
        return r;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _socket.Dispose();
        _stop.Dispose();
    }
}
