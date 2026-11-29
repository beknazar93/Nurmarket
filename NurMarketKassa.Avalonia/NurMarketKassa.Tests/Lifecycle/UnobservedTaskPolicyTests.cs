using System.Net.Http;
using System.Net.Sockets;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Lifecycle;

/// <summary>2026-11-28 (скорость и надёжность): обрыв сети в «забытой» фоновой задаче (HTTP/2 handshake, сброс соединения, таймаут) и освобождённый окном замок — не отчёт об ошибке
/// программы; всё остальное по-прежнему ошибка.</summary>
public sealed class UnobservedTaskPolicyTests
{
    [Fact]
    public void Http2HandshakeReset_IsBenign()
    {
        var ex = new AggregateException(new HttpRequestException("An HTTP/2 connection could not be established", new IOException("reset", new SocketException(10054))));
        UnobservedTaskPolicy.IsBenignNetworkOrDisposed(ex).Should().BeTrue();
    }

    [Fact]
    public void WrappedSocketException_IsBenign()
    {
        var ex = new AggregateException(new InvalidOperationException("обёртка", new SocketException(10060)));
        UnobservedTaskPolicy.IsBenignNetworkOrDisposed(ex).Should().BeTrue();
    }

    [Fact]
    public void DisposedSemaphore_IsBenign()
    {
        var ex = new AggregateException(new ObjectDisposedException("System.Threading.SemaphoreSlim"));
        UnobservedTaskPolicy.IsBenignNetworkOrDisposed(ex).Should().BeTrue();
    }

    [Fact]
    public void DisposedUiObject_IsNotBenign()
    {
        UnobservedTaskPolicy.IsBenignNetworkOrDisposed(new AggregateException(new ObjectDisposedException("SomeWindow"))).Should().BeFalse();
    }

    [Fact]
    public void ProgramBug_IsNotBenign()
    {
        UnobservedTaskPolicy.IsBenignNetworkOrDisposed(new AggregateException(new NullReferenceException())).Should().BeFalse();
    }

    [Fact]
    public void MixedWithProgramBug_IsNotBenign()
    {
        var ex = new AggregateException(new HttpRequestException("сеть"), new InvalidOperationException("баг"));
        UnobservedTaskPolicy.IsBenignNetworkOrDisposed(ex).Should().BeFalse();
    }
}
