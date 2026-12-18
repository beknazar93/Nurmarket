using FluentAssertions;
using Microsoft.Extensions.Logging;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Updates;

/// <summary>2026-12-17 (аудит: тихие фоновые ошибки): <see cref="TaskFireAndForgetExtensions.FireAndForget"/> пишет упавшую фоновую задачу в журнал и ничего не бросает.</summary>
[Collection("PosLoggerObserver")]
public sealed class FireAndForgetTests
{
    private static async Task<List<string>> CaptureAsync(Func<Task> act)
    {
        var lines = new List<string>();
        var prev = PosLogger.Observer;
        PosLogger.Observer = (level, category, message) =>
        {
            lock (lines)
                lines.Add($"{category}|{message}");
        };
        try
        {
            await act();
            await Task.Delay(150); // продолжение выполняется синхронно с завершением задачи — запас на планировщик
        }
        finally
        {
            PosLogger.Observer = prev;
        }
        lock (lines)
            return lines.ToList();
    }

    [Fact]
    public async Task FaultedTask_IsLogged_WithPlace_AndDoesNotThrow()
    {
        var lines = await CaptureAsync(() =>
        {
            Task.Run(async () =>
            {
                await Task.Yield();
                throw new InvalidOperationException("сервер не ответил");
            }).FireAndForget("тест: деньги");
            return Task.CompletedTask;
        });

        lines.Should().Contain(l => l.StartsWith("WARNING|") && l.Contains("тест: деньги") && l.Contains("InvalidOperationException") && l.Contains("сервер не ответил"));
    }

    [Fact]
    public async Task AlreadyFaultedTask_IsLogged()
    {
        var lines = await CaptureAsync(() =>
        {
            Task.FromException(new TimeoutException("таймаут")).FireAndForget("тест: готовая");
            return Task.CompletedTask;
        });

        lines.Should().Contain(l => l.Contains("тест: готовая") && l.Contains("TimeoutException"));
    }

    [Fact]
    public async Task SuccessAndCancellation_AreNotLogged()
    {
        var lines = await CaptureAsync(() =>
        {
            Task.Run(() => { }).FireAndForget("тест: успех");
            Task.FromCanceled(new CancellationToken(true)).FireAndForget("тест: отмена");
            Task.CompletedTask.FireAndForget("тест: готово");
            return Task.CompletedTask;
        });

        lines.Should().NotContain(l => l.Contains("Фоновая задача"));
    }
}
