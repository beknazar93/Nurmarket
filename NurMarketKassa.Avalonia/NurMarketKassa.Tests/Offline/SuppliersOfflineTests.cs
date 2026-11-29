using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;

namespace NurMarketKassa.Tests.Offline;

/// <summary>2026-11-28 (владелец: «если интернет пропал, поставщики не грузятся! Исправь»): сохранённая копия списка поставщиков (SuppliersSnapshotStore) и единая политика загрузки
/// (SuppliersLoadPolicy): запись/чтение, битый файл и копия .bak, чужая компания, прежняя память приёмки, любой сбой сервера → копия сразу, таймаут, отмена вызывающим,
/// возврат связи. Файлы — только во временной папке данных (NURMARKET_DATA_ROOT). Сервер — WireMock; общая коллекция с приёмкой (тот же файл suppliers-cache.json).</summary>
[Collection("BackgroundReceivingQueue")]
public sealed class SuppliersOfflineTests : IDisposable
{
    private readonly string? _savedAccountKey = UserPreferences.Instance.LastDataAccountKey;

    public SuppliersOfflineTests()
    {
        UserPreferences.Instance.LastDataAccountKey = "c:test-co-1";
        SuppliersSnapshotStore.ResetForTests();
    }

    public void Dispose()
    {
        SuppliersSnapshotStore.ResetForTests();
        UserPreferences.Instance.LastDataAccountKey = _savedAccountKey;
    }

    private static SupplierInfo Info(string id, string name, string phone = "+996700000001", string inn = "12345678901234") =>
        new(id, name, phone, id + "@mail.kg", "ОсОО " + name, inn, "12345678", "1234567890", "123456", "г. Бишкек, ул. Тестовая 1", new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Local));

    private static SupplierSummary Sum(SupplierInfo info, double debt) =>
        new(info, debt, 25, 10, new DateTime(2026, 12, 5), 40, new DateTime(2026, 11, 20), true);

    private static Func<CancellationToken, Task<List<SupplierInfo>>> Server(params SupplierInfo[] list) => _ => Task.FromResult(list.ToList());

    private static Func<CancellationToken, Task<List<SupplierInfo>>> Fails(Exception ex) => _ => Task.FromException<List<SupplierInfo>>(ex);

    // ------------------------------------------------------------------ копия на диске

    [Fact]
    public void Snapshot_keeps_every_requisite_and_the_debt_summaries()
    {
        var a = Info("sa", "Альфа");
        var b = Info("sb", "Бета", "+996700000002", "");
        SuppliersSnapshotStore.SaveList(new[] { b, a });
        SuppliersSnapshotStore.SaveSummaries(new[] { Sum(a, 150.5) });

        var snap = SuppliersSnapshotStore.Load();

        snap.Should().NotBeNull();
        snap!.FromLegacy.Should().BeFalse();
        snap.Items.Select(x => x.Name).Should().Equal("Альфа", "Бета");
        snap.Items[0].Should().BeEquivalentTo(a, "реквизиты (почта, ОсОО, ИНН, ОКПО, счёт, БИК, адрес, дата) возвращаются целиком");
        snap.SavedAt.Should().BeCloseTo(DateTimeOffset.Now, TimeSpan.FromMinutes(1));
        snap.SummariesAt.Should().NotBeNull();
        snap.Summaries.Should().ContainSingle().Which.Value.Should().Match<SupplierSummary>(s => s.Debt == 150.5 && s.Prepayment == 25 && s.Overdue == 10 && s.NextDueAmount == 40
                                                                                                  && s.NextDue == new DateTime(2026, 12, 5) && s.LastPurchase == new DateTime(2026, 11, 20) && s.Loaded && s.Info.Id == "sa");
    }

    [Fact]
    public void A_fresh_list_keeps_the_summaries_of_suppliers_that_are_still_there()
    {
        var a = Info("sa", "Альфа");
        var b = Info("sb", "Бета");
        SuppliersSnapshotStore.SaveList(new[] { a, b });
        SuppliersSnapshotStore.SaveSummaries(new[] { Sum(a, 10), Sum(b, 20) });

        SuppliersSnapshotStore.SaveList(new[] { a, Info("sc", "Гамма") }); // «Бета» пропала с сервера

        var snap = SuppliersSnapshotStore.Load()!;
        snap.Items.Select(x => x.Id).Should().BeEquivalentTo("sa", "sc");
        snap.Summaries.Keys.Should().Equal("sa");
    }

    [Fact]
    public void Summaries_not_loaded_from_the_server_are_not_saved()
    {
        var a = Info("sa", "Альфа");
        SuppliersSnapshotStore.SaveList(new[] { a });
        SuppliersSnapshotStore.SaveSummaries(new[] { Sum(a, 99) with { Loaded = false } });

        SuppliersSnapshotStore.Load()!.Summaries.Should().BeEmpty("сводка «не загрузилось» не должна стать «долг 0» в копии");
    }

    [Fact]
    public void An_empty_answer_never_wipes_a_good_snapshot()
    {
        SuppliersSnapshotStore.SaveList(new[] { Info("sa", "Альфа") });

        SuppliersSnapshotStore.SaveList(Array.Empty<SupplierInfo>());

        SuppliersSnapshotStore.Load()!.Items.Should().ContainSingle().Which.Name.Should().Be("Альфа");
    }

    [Fact]
    public void A_snapshot_of_another_company_is_never_read()
    {
        UserPreferences.Instance.LastDataAccountKey = "c:company-a";
        SuppliersSnapshotStore.SaveList(new[] { Info("sa", "Альфа") });
        SuppliersSnapshotStore.Load().Should().NotBeNull("своя компания копию видит");

        UserPreferences.Instance.LastDataAccountKey = "c:company-b";

        SuppliersSnapshotStore.Load().Should().BeNull("поставщиков другой компании не показываем");
        UserPreferences.Instance.LastDataAccountKey = "c:company-a";
        SuppliersSnapshotStore.Load()!.Items.Should().ContainSingle();
    }

    [Fact]
    public void A_damaged_file_is_restored_from_the_bak_copy_and_never_throws()
    {
        SuppliersSnapshotStore.SaveList(new[] { Info("sa", "Альфа") });
        SuppliersSnapshotStore.SaveList(new[] { Info("sa", "Альфа"), Info("sb", "Бета") }); // вторая запись оставляет первую в .bak
        File.Exists(SuppliersSnapshotStore.FilePath + ".bak").Should().BeTrue();

        File.WriteAllText(SuppliersSnapshotStore.FilePath, "{ это не json ]");

        var snap = SuppliersSnapshotStore.Load();
        snap.Should().NotBeNull("целая прежняя запись берётся из .bak");
        snap!.Items.Should().ContainSingle().Which.Name.Should().Be("Альфа");

        // Ни файла, ни копии — «копии нет», а не исключение.
        SuppliersSnapshotStore.ResetForTests();
        Directory.CreateDirectory(Path.GetDirectoryName(SuppliersSnapshotStore.FilePath)!);
        File.WriteAllText(SuppliersSnapshotStore.FilePath, "мусор");
        SuppliersSnapshotStore.Load().Should().BeNull();
        File.WriteAllText(SuppliersSnapshotStore.FilePath, "{\"Items\":\"не список\"}");
        SuppliersSnapshotStore.Load().Should().BeNull();
    }

    [Fact]
    public void The_format_is_extensible_unknown_fields_and_newer_versions_are_ignored()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SuppliersSnapshotStore.FilePath)!);
        File.WriteAllText(SuppliersSnapshotStore.FilePath,
            "{\"Version\":7,\"CompanyId\":\"\",\"SavedAt\":\"2026-11-27T10:00:00+06:00\",\"Future\":{\"x\":1},\"Items\":[{\"Id\":\"sx\",\"Name\":\"Икс\",\"Phone\":\"+996555\",\"NewField\":5}],\"Summaries\":[{\"SupplierId\":\"sx\",\"Debt\":12.5,\"Other\":true}]}");

        var snap = SuppliersSnapshotStore.Load();

        snap.Should().NotBeNull();
        snap!.Items.Should().ContainSingle().Which.Should().Match<SupplierInfo>(s => s.Id == "sx" && s.Name == "Икс" && s.Phone == "+996555" && s.Email == "");
        snap.Summaries["sx"].Debt.Should().Be(12.5);
        snap.SavedAt.Should().Be(DateTimeOffset.Parse("2026-11-27T10:00:00+06:00"));
    }

    [Fact]
    public void The_old_acceptance_memory_is_used_when_there_is_no_new_file()
    {
        PurchaseReceivingService.RememberSuppliers(new[] { new SupplierInfo("s9", "Девятый", "+996700000009", "", "", "123456789", "", "", "", "", null) });
        File.Exists(SuppliersSnapshotStore.FilePath).Should().BeFalse();

        var snap = SuppliersSnapshotStore.Load();

        snap.Should().NotBeNull();
        snap!.FromLegacy.Should().BeTrue("обновление не должно оставить клиента без списка: прежний suppliers-cache.json читается");
        snap.Items.Should().ContainSingle().Which.Should().Match<SupplierInfo>(s => s.Id == "s9" && s.Name == "Девятый" && s.Phone == "+996700000009" && s.Inn == "123456789");
        snap.Summaries.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ политика «сеть упала → копия»

    [Fact]
    public async Task A_good_answer_is_returned_fresh_and_saved()
    {
        var load = await SuppliersLoadPolicy.LoadAsync(Server(Info("sa", "Альфа")));

        load.FromCache.Should().BeFalse();
        load.CachedAt.Should().BeNull();
        load.Items.Should().ContainSingle();
        SuppliersSnapshotStore.Load()!.Items.Should().ContainSingle().Which.Id.Should().Be("sa");
    }

    public static IEnumerable<object[]> Failures() => new[]
    {
        new object[] { new HttpRequestException("нет сети") },
        new object[] { new HttpRequestException("DNS", new System.Net.Sockets.SocketException(11001)) },
        new object[] { new TimeoutException() },
        new object[] { new TaskCanceledException() },
        new object[] { new ApiException("boom", 500) },
        new object[] { new ApiException("bad gateway", 502) },
        new object[] { new ApiException("timeout", 408) },
        new object[] { new ApiException("throttled", 429) },
        new object[] { new ApiException("session", 401) },
        new object[] { new ApiException("forbidden", 403) },
        new object[] { new JsonException("html вместо json") },
        new object[] { new IOException("обрыв") },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task Any_server_failure_returns_the_saved_copy_at_once(Exception failure)
    {
        await SuppliersLoadPolicy.LoadAsync(Server(Info("sa", "Альфа"), Info("sb", "Бета")));

        var sw = Stopwatch.StartNew();
        var load = await SuppliersLoadPolicy.LoadAsync(Fails(failure));

        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3), "копия берётся сразу, а не после долгого ожидания");
        load.FromCache.Should().BeTrue($"{failure.GetType().Name}: сервер недоступен — список из копии");
        load.Items.Select(x => x.Name).Should().Equal("Альфа", "Бета");
        load.CachedAt.Should().NotBeNull();
        load.Snapshot!.SavedAt.Should().BeCloseTo(DateTimeOffset.Now, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task A_silent_server_does_not_hold_the_list_longer_than_the_budget()
    {
        await SuppliersLoadPolicy.LoadAsync(Server(Info("sa", "Альфа")));

        var sw = Stopwatch.StartNew();
        var load = await SuppliersLoadPolicy.LoadAsync(async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct); // сервер молчит («чёрная дыра»)
            return new List<SupplierInfo>();
        }, budgetForTests: TimeSpan.FromMilliseconds(300));

        load.FromCache.Should().BeTrue();
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Without_a_copy_the_error_is_thrown_and_a_silent_server_gives_a_clear_timeout()
    {
        var act = async () => await SuppliersLoadPolicy.LoadAsync(Fails(new ApiException("boom", 500)));
        (await act.Should().ThrowAsync<ApiException>("копии нет — честный отказ, окно покажет «Повторить»")).Which.StatusCode.Should().Be(500);

        var sw = Stopwatch.StartNew();
        var slow = async () => await SuppliersLoadPolicy.LoadAsync(async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new List<SupplierInfo>();
        }, budgetForTests: TimeSpan.FromMilliseconds(250));
        await slow.Should().ThrowAsync<TimeoutException>("не «Операция прервана», а «сервер не ответил»");
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5), "вечной загрузки нет");
    }

    [Fact]
    public async Task Closing_the_window_cancels_and_never_substitutes_the_copy()
    {
        await SuppliersLoadPolicy.LoadAsync(Server(Info("sa", "Альфа")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = async () => await SuppliersLoadPolicy.LoadAsync(ct => Task.FromCanceled<List<SupplierInfo>>(ct), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task When_the_network_returns_the_list_is_fresh_again_and_the_copy_is_updated()
    {
        await SuppliersLoadPolicy.LoadAsync(Server(Info("sa", "Альфа")));
        (await SuppliersLoadPolicy.LoadAsync(Fails(new HttpRequestException("нет сети")))).FromCache.Should().BeTrue();

        var again = await SuppliersLoadPolicy.LoadAsync(Server(Info("sa", "Альфа"), Info("sn", "Новый")));

        again.FromCache.Should().BeFalse("связь вернулась — плашка «из копии» исчезает");
        again.Items.Should().HaveCount(2);
        SuppliersSnapshotStore.Load()!.Items.Select(x => x.Id).Should().BeEquivalentTo("sa", "sn");
    }

    [Fact]
    public async Task Another_company_gets_no_copy_and_therefore_a_real_error()
    {
        UserPreferences.Instance.LastDataAccountKey = "c:company-a";
        await SuppliersLoadPolicy.LoadAsync(Server(Info("sa", "Альфа")));
        UserPreferences.Instance.LastDataAccountKey = "c:company-b";

        var act = async () => await SuppliersLoadPolicy.LoadAsync(Fails(new HttpRequestException("нет сети")));

        await act.Should().ThrowAsync<HttpRequestException>("чужих поставщиков не показываем даже без связи");
    }

    // ------------------------------------------------------------------ через настоящие службы и поддельный сервер

    private static async Task<(NurMarketApiClient Api, IDisposable Restore)> UseApiAsync(FakeNurCrmServer s)
    {
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = s.Url });
        await api.LoginAsync("cashier@test.kg", "12345678");
        var previous = PosApp.CatalogApi;
        PosApp.CatalogApi = new CatalogApiService(api);
        return (api, new Restorer(() => PosApp.CatalogApi = previous));
    }

    private sealed class Restorer(Action act) : IDisposable
    {
        public void Dispose() => act();
    }

    private const string TwoSuppliers = "{\"results\":[{\"id\":\"sa\",\"full_name\":\"Альфа\",\"phone\":\"+996700000001\",\"email\":\"a@mail.kg\",\"inn\":\"11111111111111\"},"
                                        + "{\"id\":\"sb\",\"full_name\":\"Бета\",\"phone\":\"+996700000002\",\"llc\":\"ОсОО Бета\"}]}";

    private static void StubClients(FakeNurCrmServer s, int status, string body)
    {
        s.Server.ResetMappings();
        s.StubLogin();
        s.StubProfile();
        s.Json("GET", "/api/main/clients/", status, body);
    }

    [Fact]
    public async Task Receiving_supplier_list_falls_back_to_the_copy_and_tells_when_it_was_saved()
    {
        using var server = new FakeNurCrmServer();
        StubClients(server, 200, TwoSuppliers);
        var (_, restore) = await UseApiAsync(server);
        using var _ = restore;

        var fresh = await PurchaseReceivingService.Instance.LoadSuppliersWithSourceAsync();
        fresh.CachedAt.Should().BeNull();
        fresh.Suppliers.Select(x => x.Name).Should().Equal("Альфа", "Бета");

        StubClients(server, 503, "{\"detail\":\"unavailable\"}");
        var offline = await PurchaseReceivingService.Instance.LoadSuppliersWithSourceAsync();

        offline.CachedAt.Should().NotBeNull("приёмка видит, что список из сохранённой копии");
        offline.Suppliers.Select(x => x.Id).Should().Equal("sa", "sb");
        offline.Suppliers[0].Should().Be(new PurchaseReceivingService.Supplier("sa", "Альфа", "11111111111111", "+996700000001"));
        SuppliersSnapshotStore.Load()!.Items[0].Email.Should().Be("a@mail.kg", "в копию попадают полные реквизиты, а не только название и телефон");
    }

    [Fact]
    public async Task The_suppliers_window_service_returns_list_and_debts_from_the_copy_without_the_network()
    {
        using var server = new FakeNurCrmServer();
        StubClients(server, 200, TwoSuppliers);
        server.Json("GET", "/api/main/clients/sa/kpis/", 200, "{\"debt\":{\"amount\":\"150.00\",\"count\":1},\"prepayment\":{\"amount\":\"0\",\"count\":0},\"sale\":{\"amount\":\"0\",\"count\":0}}");
        server.Json("GET", "/api/main/clients/sb/kpis/", 200, "{\"debt\":{\"amount\":\"0\",\"count\":0},\"prepayment\":{\"amount\":\"0\",\"count\":0},\"sale\":{\"amount\":\"0\",\"count\":0}}");
        server.Json("GET", "/api/main/clients/sa/deals/", 200, "{\"results\":[]}");
        server.Json("GET", "/api/main/suppliers/receipts/", 200, "{\"results\":[]}");
        var (api, restore) = await UseApiAsync(server);
        using var _ = restore;
        var svc = new SupplierApiService(api);

        var online = await svc.ListWithSnapshotAsync();
        online.FromCache.Should().BeFalse();
        await svc.LoadSummariesAsync(online.Items, null);

        server.Server.ResetMappings(); // связь пропала: на любой запрос — тишина/ошибка
        server.StubLogin();
        server.Error("GET", "/api/main/clients/", 502);
        var offline = await new SupplierApiService(api).ListWithSnapshotAsync();

        offline.FromCache.Should().BeTrue();
        offline.Items.Select(x => x.Name).Should().Equal("Альфа", "Бета");
        offline.Snapshot!.Summaries["sa"].Should().Match<SupplierSummary>(s => Math.Abs(s.Debt - 150) < 0.001 && s.Loaded, "долги — на время копии");
        offline.Snapshot.Summaries["sb"].Debt.Should().Be(0);
    }
}
