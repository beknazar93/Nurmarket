using System.Net;

namespace Rongta.Scales;

/// <summary>Старые весы (прошивка LB1.00). Здесь только чтение: запись товаров на них уже есть в кассе (RongtaUdpScaleService).</summary>
public sealed class RongtaV1Session : IAsyncDisposable
{
    private const uint GoodsStart = 0x800000;
    private const int RecordLength = 64;
    private readonly RongtaLink _link;

    private RongtaV1Session(RongtaLink link) => _link = link;

    public static async Task<RongtaV1Session> OpenAsync(IPEndPoint address, CancellationToken ct = default)
    {
        var link = new RongtaLink(address);
        try
        {
            await link.ExchangeAsync(RongtaWire.Hello(DateTime.Now), ct: ct).ConfigureAwait(false);
            return new RongtaV1Session(link);
        }
        catch
        {
            link.Dispose();
            throw;
        }
    }

    /// <summary>Чтение блока: номер блока 24 бита.</summary>
    internal static byte[] ReadFrame(uint block) =>
        RongtaWire.V1(0x0E, 3, new[] { (byte)block, (byte)(block >> 8), (byte)(block >> 16) });

    public async Task<IReadOnlyList<RongtaItem>> ReadGoodsAsync(CancellationToken ct = default)
    {
        var items = new List<RongtaItem>();
        for (uint n = 0; n < 0x4000; n++)
        {
            var r = await _link.ExchangeAsync(ReadFrame(GoodsStart + n), x => x.Length >= 259 && x[0] == 0x0E && x[1] == 0x03, ct).ConfigureAwait(false);
            if (r[3] == 0xFF)
                break;
            for (var i = 0; i < 4; i++)
                if (RongtaItem.FromV1(r.AsSpan(3 + i * RecordLength, RecordLength)) is { } item)
                    items.Add(item);
        }
        return items;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _link.ExchangeAsync(RongtaWire.Bye(false)).ConfigureAwait(false);
        }
        catch (RongtaOfflineException)
        {
            // весы уже выключили
        }
        _link.Dispose();
    }
}
