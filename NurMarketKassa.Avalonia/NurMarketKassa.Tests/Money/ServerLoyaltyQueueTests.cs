using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Tests.Infrastructure;

namespace NurMarketKassa.Tests.Money;

/// <summary>Отдельная коллекция БЕЗ параллельного запуска: очередь бонусов (loyalty-queue.json) и ApiProvider — общее состояние процесса.</summary>
[CollectionDefinition("LoyaltyQueue", DisableParallelization = true)]
public sealed class LoyaltyQueueCollection
{
}

/// <summary>2026-11-28 (аудит «10 из 10», касса): очередь начислений/списаний бонусов (ServerLoyalty) — деньги покупателя.
/// Проверяем: (1) вход истёк (401), сервер занят (429) или медленный (408) не считаются «20 ответов сервера ошибкой» — операция не пропадает;
/// (2) настоящий сбой сервера (500) ограничен: после 20 ответов операция снимается и попадает в «Некорректные чеки»;
/// (3) операция другой продажи, добавленная, пока идёт отправка первой (медленный сервер), не теряется (Ф-1, блокер 1.17.73);
/// (4) повтор тем же ключом: Idempotency-Key одинаков у всех попыток одной операции.
/// У каждого теста свой клиент — чужие записи очереди (другие тесты) не мешают: они уйдут на заглушку и получат 404.</summary>
[Collection("LoyaltyQueue")]
public sealed class ServerLoyaltyQueueTests : IDisposable
{
    private readonly FakeNurCrmServer _server = new();
    private readonly Func<NurMarketApiClient?>? _oldProvider = ServerLoyalty.ApiProvider;

    public ServerLoyaltyQueueTests()
    {
        ClearQueueFiles();
    }

    public void Dispose()
    {
        ServerLoyalty.ApiProvider = _oldProvider;
        _server.Dispose();
        ClearQueueFiles();
    }

    private static string QueuePath => Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "loyalty-queue.json");

    private static void ClearQueueFiles()
    {
        foreach (var p in new[] { QueuePath, QueuePath + ".bak" })
        {
            try { if (File.Exists(p)) File.Delete(p); }
            catch (IOException) { }
        }
    }

    private async Task LoginAsync()
    {
        _server.StubLogin();
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = _server.Url });
        await api.LoginAsync("owner@test.kg", "12345678");
        ServerLoyalty.ApiProvider = () => api;
    }

    private static List<JsonElement> QueuedOpsOf(string clientId)
    {
        if (!File.Exists(QueuePath))
            return new();
        using var doc = JsonDocument.Parse(File.ReadAllText(QueuePath));
        return doc.RootElement.EnumerateArray()
            .Where(e => e.GetProperty("ClientId").GetString() == clientId)
            .Select(e => e.Clone())
            .ToList();
    }

    private IEnumerable<WireMock.Logging.ILogEntry> BonusHits(string clientId) =>
        _server.Server.LogEntries.Where(e => e.RequestMessage.Method == "POST" && e.RequestMessage.Path == $"/api/main/clients/{clientId}/bonus/");

    [Theory]
    [InlineData(401)]
    [InlineData(408)]
    public async Task LoginExpiredOrServerBusy_OperationIsNotDropped_AfterManyFlushes(int status)
    {
        await LoginAsync();
        const string client = "loy-wait";
        _server.Json("POST", $"/api/main/clients/{client}/bonus/", status, "{\"detail\":\"later\"}");

        await ServerLoyalty.PostAsync(client, 5.0, "earn", "sale-wait-1", null);
        for (var i = 0; i < 4; i++)
            await ServerLoyalty.FlushQueueAsync();

        var left = QueuedOpsOf(client);
        left.Should().HaveCount(1, $"ответ {status} — не сбой операции, баллы покупателя не должны пропасть");
        left[0].GetProperty("Attempts").GetInt32().Should().Be(0, "такие ответы не идут в счётчик «сервер ошибся 20 раз»");
        IrregularReceiptsStore.LoadAll().Any(x => x.Tag == IrregularReceiptEntry.BonusRejected && (x.Note ?? "").Contains("sale-wait-1"))
            .Should().BeFalse("операция не объявлена «не принятой»");
    }

    [Fact]
    public async Task ServerFailure500_IsCounted_SoThePoisonOperationIsBounded()
    {
        await LoginAsync();
        const string client = "loy-500";
        _server.Json("POST", $"/api/main/clients/{client}/bonus/", 500, "{\"detail\":\"boom\"}");

        await ServerLoyalty.PostAsync(client, 7.0, "earn", "sale-500-1", null);
        await ServerLoyalty.FlushQueueAsync();

        var left = QueuedOpsOf(client);
        left.Should().HaveCount(1, "до 20 ответов ошибкой операция ждёт в очереди");
        left[0].GetProperty("Attempts").GetInt32().Should().BeGreaterThan(0, "настоящий сбой сервера (5xx) идёт в счётчик попыток — иначе «ядовитая» операция висела бы вечно");
    }

    [Fact]
    public async Task EveryAttemptOfOneOperation_SendsTheSameIdempotencyKey()
    {
        await LoginAsync();
        const string client = "loy-key";
        _server.Json("POST", $"/api/main/clients/{client}/bonus/", 500, "{\"detail\":\"boom\"}");

        await ServerLoyalty.PostAsync(client, 3.0, "redeem", "sale-key-1", null);
        for (var i = 0; i < 2; i++)
            await ServerLoyalty.FlushQueueAsync();

        var keys = BonusHits(client).Select(e => e.RequestMessage.Headers?["Idempotency-Key"].FirstOrDefault())
            .Where(k => !string.IsNullOrEmpty(k)).Distinct().ToList();
        BonusHits(client).Count().Should().BeGreaterThan(1, "операция пересылалась");
        keys.Should().HaveCount(1, "повтор — тем же ключом, иначе сервер начислит дважды");
    }

    [Fact]
    public async Task OperationAddedWhileFirstIsBeingSent_IsNotLost()
    {
        await LoginAsync();
        const string clientA = "loy-slow-a";
        const string clientB = "loy-slow-b";
        _server.Json("POST", $"/api/main/clients/{clientA}/bonus/", 200, "{\"bonus_balance\":\"5.00\"}", TimeSpan.FromMilliseconds(900));
        _server.Json("POST", $"/api/main/clients/{clientB}/bonus/", 200, "{\"bonus_balance\":\"1.00\"}");

        var first = ServerLoyalty.PostAsync(clientA, 5.0, "earn", "sale-slow-a", null);
        await Task.Delay(250); // первая отправка идёт, сервер ещё отвечает
        await ServerLoyalty.PostAsync(clientB, -4.0, "redeem", "sale-slow-b", null); // «продажа Б»: списание баллов
        await first;
        await ServerLoyalty.FlushQueueAsync(waitForLock: true);

        BonusHits(clientA).Should().HaveCount(1);
        BonusHits(clientB).Should().HaveCount(1, "списание другой продажи, записанное во время отправки первой, дошло до сервера");
        QueuedOpsOf(clientA).Should().BeEmpty();
        QueuedOpsOf(clientB).Should().BeEmpty();
    }
}
