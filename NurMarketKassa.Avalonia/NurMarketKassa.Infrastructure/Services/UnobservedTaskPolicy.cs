using System.Net.Http;
using System.Net.Sockets;

namespace NurMarketKassa.Services;

/// <summary>2026-11-28 (скорость и надёжность): необнаруженная ошибка фоновой задачи, которая целиком состоит из «сеть оборвалась» (HTTP/2 handshake, сброс соединения,
/// таймаут) или «замок/токен отмены уже освобождён окном», — не ошибка программы: связь может пропасть в любую секунду, задача «выстрелила и забыла».
/// В журнал такое идёт предупреждением (WARNING), без отчёта «Произошла ошибка» в поддержку (раньше каждый обрыв — ERROR и письмо в поддержку, 28.11 02:35).
/// Любая другая ошибка (NullReference, InvalidOperation и т. п.) по-прежнему ERROR и отчёт.</summary>
public static class UnobservedTaskPolicy
{
    public static bool IsBenignNetworkOrDisposed(AggregateException exception)
    {
        var inners = exception.Flatten().InnerExceptions;
        return inners.Count > 0 && inners.All(IsBenign);
    }

    private static bool IsBenign(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is HttpRequestException or SocketException or TimeoutException or OperationCanceledException)
                return true;
            // освобождённые окном замок/источник отмены: поиск закрыли, запрос ещё доработал
            if (e is ObjectDisposedException { ObjectName: { } name }
                && (name.Contains("SemaphoreSlim", StringComparison.Ordinal) || name.Contains("CancellationTokenSource", StringComparison.Ordinal)))
                return true;
        }

        return false;
    }
}
