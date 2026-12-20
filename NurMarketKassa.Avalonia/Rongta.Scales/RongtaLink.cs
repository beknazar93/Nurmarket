using System.Net;
using System.Net.Sockets;

namespace Rongta.Scales;

/// <summary>Один кадр, один ответ, по очереди. UDP теряет пакеты, поэтому есть повторы, а опоздавшие ответы отбрасываются.</summary>
public sealed class RongtaLink : IDisposable
{
    private readonly Socket _socket;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly byte[] _buffer = new byte[2048];
    private readonly TimeSpan _timeout;
    private readonly int _tries;

    public RongtaLink(IPEndPoint address, TimeSpan? timeout = null, int tries = 4)
    {
        Address = address;
        _timeout = timeout ?? TimeSpan.FromSeconds(1);
        _tries = tries;
        _socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        _socket.Connect(address);
    }

    public IPEndPoint Address { get; }

    /// <param name="accept">Наш ли это ответ. Чужие и опоздавшие пропускаем.</param>
    public async Task<byte[]> ExchangeAsync(byte[] frame, Func<byte[], bool>? accept = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Drain();
            for (var i = 0; i < _tries; i++)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(_timeout);
                try
                {
                    await _socket.SendAsync(frame, SocketFlags.None, wait.Token).ConfigureAwait(false);
                    while (true)
                    {
                        var n = await _socket.ReceiveAsync(_buffer, SocketFlags.None, wait.Token).ConfigureAwait(false);
                        var reply = _buffer.AsSpan(0, n).ToArray();
                        if (accept is null || accept(reply))
                            return reply;
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // тишина: повторяем
                }
                catch (SocketException)
                {
                    // порт закрыт или нет сети: это тоже «не отвечают»
                    await Task.Delay(50, ct).ConfigureAwait(false);
                }
            }
            throw new RongtaOfflineException(Address.Address.ToString());
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Drain()
    {
        try
        {
            while (_socket.Available > 0)
                _socket.Receive(_buffer);
        }
        catch (SocketException)
        {
            // старый отказ ICMP, нам он не нужен
        }
    }

    public void Dispose() => _socket.Dispose();
}
