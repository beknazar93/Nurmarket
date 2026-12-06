namespace NurMarketKassa.Services;

/// <summary>2026-12-05 (долгая оплата на плохой связи): у старого пути оплаты и досылки очереди одна и та же серверная корзина (sales/start отдаёт основную), а досылка после
/// 6-секундного срока подготовки начинается, пока касса обслуживает следующих. Одновременно они смешали бы позиции двух чеков (досылка итог корзины не сверяет), поэтому корзиной
/// владеет кто-то один. Оплата кассира главнее: досылка, ещё не отправившая checkout, прерывается и откладывается; уже отправившую — оплата ждёт в пределах своего срока.</summary>
internal static class ServerCartGate
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly object Sync = new();
    private static int _paymentsWaiting;
    private static ReplayLease? _replay;

    /// <summary>Корзина для оплаты кассира.</summary>
    public static async Task<IDisposable> EnterPaymentAsync(CancellationToken ct)
    {
        lock (Sync)
        {
            _paymentsWaiting++;
            _replay?.Preempt();
        }

        try
        {
            await Gate.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            lock (Sync)
                _paymentsWaiting--;
        }

        return new PaymentLease();
    }

    /// <summary>Корзина для досылки очереди: <see cref="ReplayLease.Token"/> отменяется, как только корзина понадобилась кассиру (до <see cref="ReplayLease.TryCommit"/>).</summary>
    public static async Task<ReplayLease> EnterReplayAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        var lease = new ReplayLease(ct);
        lock (Sync)
        {
            _replay = lease;
            if (_paymentsWaiting > 0)
                lease.Preempt();
        }

        return lease;
    }

    private sealed class PaymentLease : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                Gate.Release();
        }
    }

    internal sealed class ReplayLease : IDisposable
    {
        private readonly CancellationTokenSource _cts;
        private bool _committed;
        private bool _released;

        internal ReplayLease(CancellationToken ct) => _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        public CancellationToken Token => _cts.Token;

        public bool Preempted { get; private set; }

        /// <summary>Вызывается под <see cref="Sync"/>.</summary>
        internal void Preempt()
        {
            if (_committed || _released)
                return;
            Preempted = true;
            _cts.Cancel();
        }

        /// <summary>Перед отправкой checkout: true — дальше досылку не прерывают; false — корзину уже забирает оплата, отправлять нельзя.</summary>
        public bool TryCommit()
        {
            lock (Sync)
            {
                if (Preempted)
                    return false;
                _committed = true;
                return true;
            }
        }

        public void Dispose()
        {
            lock (Sync)
            {
                if (_released)
                    return;
                _released = true;
                if (ReferenceEquals(_replay, this))
                    _replay = null;
            }

            _cts.Dispose();
            Gate.Release();
        }
    }
}
