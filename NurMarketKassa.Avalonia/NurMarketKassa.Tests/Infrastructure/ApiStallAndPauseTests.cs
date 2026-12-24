using System.Diagnostics;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Infrastructure;

/// <summary>2026-12-20 (журнал клиента 1.18.12: «SLOW GET products/changes 375,3 с (сервер 19 мс)»): (1) запрос ленты, на который сервер не отвечает, обрывается по сроку, а следующий
/// опрос проходит (место в очереди освобождено); (2) сторож пауз процесса (сон/заморозка ПК) отличает паузу от медленного сервера. Заглушка WireMock, без боевых данных.</summary>
public sealed class ApiStallAndPauseTests : IDisposable
{
    private readonly FakeNurCrmServer _server = new();

    public void Dispose()
    {
        ProcessPauseDetector.ResetForTests();
        _server.Dispose();
    }

    [Fact]
    public async Task FeedPoll_ServerNeverAnswers_EndsByTimeout_AndNextPollProceeds()
    {
        _server.Slow("GET", "/api/main/products/changes/", TimeSpan.FromSeconds(60), "{\"results\":[]}");
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = _server.Url });
        await api.LoginAsync("owner@test.kg", "12345678");

        var sw = Stopwatch.StartNew();
        var act = async () => await api.GetConditionalAsync("api/main/products/changes/", null, null, CancellationToken.None, TimeSpan.FromSeconds(1.5));
        await act.Should().ThrowAsync<OperationCanceledException>("срок вышел сам — лента не висит минутами");
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));

        // Следующий опрос (сервер ожил): место в очереди освобождено, ответ приходит сразу.
        _server.Server.Reset();
        _server.Json("GET", "/api/main/products/changes/", 200, "{\"results\":[],\"next_cursor\":\"c1\"}");
        sw.Restart();
        var (_, status, _) = await api.GetConditionalAsync("api/main/products/changes/", null, null, CancellationToken.None, TimeSpan.FromSeconds(5));
        status.Should().Be(200);
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void PauseDetector_LongGapBetweenTicks_IsPause_ShortGapIsNot()
    {
        ProcessPauseDetector.ResetForTests();
        var now = DateTime.UtcNow;
        ProcessPauseDetector.NoteTick(now.AddSeconds(5)).Should().Be(TimeSpan.Zero, "обычный такт");
        ProcessPauseDetector.OverlapsPause(now.AddSeconds(-1), now.AddSeconds(6)).Should().BeFalse();

        var gap = ProcessPauseDetector.NoteTick(now.AddSeconds(5 + 340)); // ~6 минут тишины, как в журнале клиента
        gap.Should().BeCloseTo(TimeSpan.FromSeconds(340), TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void PauseDetector_RequestThroughPause_IsNotSlowServer_RequestAfterPause_Is()
    {
        ProcessPauseDetector.ResetForTests();
        var now = DateTime.UtcNow;
        ProcessPauseDetector.NoteTick(now.AddSeconds(100)); // пауза «сейчас … сейчас+100 с»

        ProcessPauseDetector.OverlapsPause(now.AddSeconds(-5), now.AddSeconds(101)).Should().BeTrue("запрос начался до паузы и закончился после — это пауза процесса");
        ProcessPauseDetector.OverlapsPause(now.AddSeconds(150), now.AddSeconds(190)).Should().BeFalse("запрос целиком после паузы — честная медленность сервера");
    }
}
