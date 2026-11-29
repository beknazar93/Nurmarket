using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-11-28 («Да, делай» владельца): запись серверной настройки ShiftAutoClose = {"enabled": false} в общий документ компании app-settings/nurmarket-mobile.
/// Подставной «сервер» документа: проверяем, что уходит ТОЛЬКО свой ключ, соседние ключи (мобилка, документы клиентов) не пропадают — ни при слиянии на сервере,
/// ни при «сервере без слияния» (тогда пропавшие ключи возвращаются), запись идемпотентна, один раз за запуск, 403/сбой — тихо, и условия «владелец/админ + Продуктовый +
/// автозакрытие 23:59 не выключено».</summary>
[Collection("ServerShiftAutoClose")]
public sealed class ServerShiftAutoCloseTests : IDisposable
{
    public ServerShiftAutoCloseTests() => ServerShiftAutoClose.ResetForTests();

    public void Dispose() => ServerShiftAutoClose.ResetForTests();

    private sealed class FakeServer
    {
        public JsonObject Doc = new();
        public bool MergeOnPatch = true;
        public Exception? ThrowOnGet;
        public Exception? ThrowOnPatch;
        public int Gets;
        public readonly List<JsonObject> PatchBodies = new();

        public Task<JsonElement> Handle(HttpMethod method, JsonObject? body)
        {
            if (method == HttpMethod.Get)
            {
                Gets++;
                if (ThrowOnGet is not null)
                    throw ThrowOnGet;
                return Task.FromResult(JsonDocument.Parse(new JsonObject { ["settings"] = Doc.DeepClone() }.ToJsonString()).RootElement.Clone());
            }
            PatchBodies.Add((JsonObject)body!.DeepClone());
            if (ThrowOnPatch is not null)
                throw ThrowOnPatch;
            if (MergeOnPatch)
            {
                foreach (var (key, value) in body)
                {
                    if (value is null)
                        Doc.Remove(key);
                    else
                        Doc[key] = value.DeepClone();
                }
            }
            else
            {
                Doc = (JsonObject)body.DeepClone(); // сервер без слияния: тело заменило документ целиком
            }
            return Task.FromResult(JsonDocument.Parse("{}").RootElement.Clone());
        }
    }

    private static FakeServer Setup(string docJson, bool conditions = true)
    {
        var server = new FakeServer { Doc = (JsonObject)JsonNode.Parse(docJson)! };
        ServerShiftAutoClose.TransportOverride = server.Handle;
        ServerShiftAutoClose.ConditionsOverride = () => conditions;
        return server;
    }

    private const string Neighbors = """
        "quotes":"[{\"id\":\"q1\"}]","waybills":[],"docsProfile":{"seller":"ИП Тест","counter":7},"someMobileKey":42
        """;

    private static void NeighborsIntact(JsonObject doc)
    {
        doc["quotes"]!.ToString().Should().Contain("q1");
        doc["waybills"].Should().NotBeNull();
        doc["docsProfile"]!["seller"]!.ToString().Should().Be("ИП Тест");
        doc["docsProfile"]!["counter"]!.GetValue<int>().Should().Be(7);
        doc["someMobileKey"]!.GetValue<int>().Should().Be(42);
    }

    [Fact]
    public async Task KeyAbsent_PatchesOnlyOwnKey_NeighborsUntouched()
    {
        var s = Setup("{" + Neighbors + "}");
        (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.Written);

        s.PatchBodies.Should().HaveCount(1);
        s.PatchBodies[0].Count.Should().Be(1, "в PATCH — только ключ ShiftAutoClose");
        s.PatchBodies[0]["ShiftAutoClose"]!["enabled"]!.GetValue<bool>().Should().BeFalse();
        s.Doc["ShiftAutoClose"]!["enabled"]!.GetValue<bool>().Should().BeFalse();
        NeighborsIntact(s.Doc);
    }

    [Fact]
    public async Task ExistingKey_KeepsOtherFields_OnlyEnabledChanges()
    {
        var s = Setup("{" + Neighbors + ",\"ShiftAutoClose\":{\"enabled\":true,\"hours\":48}}");
        (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.Written);

        s.Doc["ShiftAutoClose"]!["enabled"]!.GetValue<bool>().Should().BeFalse();
        s.Doc["ShiftAutoClose"]!["hours"]!.GetValue<int>().Should().Be(48, "срок-страховку не стираем");
        NeighborsIntact(s.Doc);
    }

    [Fact]
    public async Task ExistingModeAndHours_AreKept_OnlyEnabledIsAdded()
    {
        // новый серверный формат (ответ бэкенда 28.11): «вернуть старое» = {"mode":"hours","hours":N}; чужие поля ключа не затираем
        var s = Setup("{" + Neighbors + ",\"ShiftAutoClose\":{\"mode\":\"hours\",\"hours\":24}}");
        (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.Written);

        var written = s.PatchBodies[0]["ShiftAutoClose"]!;
        written["mode"]!.GetValue<string>().Should().Be("hours");
        written["hours"]!.GetValue<int>().Should().Be(24);
        written["enabled"]!.GetValue<bool>().Should().BeFalse();
        s.PatchBodies[0].Count.Should().Be(1);
        NeighborsIntact(s.Doc);
    }

    [Fact]
    public async Task KeyStoredAsJsonString_IsReadAndWrittenAsObject()
    {
        var s = Setup("{" + Neighbors + ",\"ShiftAutoClose\":\"{\\\"enabled\\\":true,\\\"hours\\\":72}\"}");
        (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.Written);
        s.Doc["ShiftAutoClose"]!["enabled"]!.GetValue<bool>().Should().BeFalse();
        s.Doc["ShiftAutoClose"]!["hours"]!.GetValue<int>().Should().Be(72);
        NeighborsIntact(s.Doc);
    }

    [Fact]
    public async Task AlreadyOff_WritesNothing()
    {
        var s = Setup("{" + Neighbors + ",\"ShiftAutoClose\":{\"enabled\":false}}");
        (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.AlreadyOff);
        s.PatchBodies.Should().BeEmpty("уже выключено — идемпотентно, не пишем");
    }

    [Fact]
    public async Task OncePerSession_SecondCallDoesNotTouchServer()
    {
        var s = Setup("{" + Neighbors + "}");
        (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.Written);
        var gets = s.Gets;
        (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.NotApplicable);
        s.Gets.Should().Be(gets, "второй раз за запуск — ни чтения, ни записи");
        s.PatchBodies.Should().HaveCount(1);
    }

    [Fact]
    public async Task ServerWithoutMerge_LostNeighborKeysAreRestored()
    {
        var s = Setup("{" + Neighbors + "}");
        s.MergeOnPatch = false; // тело заменяет документ — соседние ключи пропали бы
        (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.Written);

        s.PatchBodies.Should().HaveCount(2, "первая запись и возврат пропавших ключей");
        s.PatchBodies[1].ContainsKey("ShiftAutoClose").Should().BeTrue("сервер без слияния заменяет документ телом — свой ключ едет вместе с возвратом, чтобы не пропасть");
        s.Doc["ShiftAutoClose"]!["enabled"]!.GetValue<bool>().Should().BeFalse();
        s.Doc.ContainsKey("quotes").Should().BeTrue();
        s.Doc.ContainsKey("waybills").Should().BeTrue();
        s.Doc.ContainsKey("docsProfile").Should().BeTrue();
        s.Doc.ContainsKey("someMobileKey").Should().BeTrue();
    }

    [Fact]
    public async Task EmptyOrNullDocument_IsFilledWithOnlyOwnKey()
    {
        var s = Setup("{}");
        (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.Written);
        s.Doc.Count.Should().Be(1);
        s.Doc["ShiftAutoClose"]!["enabled"]!.GetValue<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task Forbidden403_IsQuiet_AndNotRetried()
    {
        var s = Setup("{" + Neighbors + "}");
        s.ThrowOnPatch = new ApiException("forbidden", 403);
        (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.Forbidden);
        var patches = s.PatchBodies.Count;
        (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.NotApplicable);
        s.PatchBodies.Count.Should().Be(patches, "после 403 повторов нет");
        s.Doc.ContainsKey("ShiftAutoClose").Should().BeFalse();
        NeighborsIntact(s.Doc);
    }

    [Fact]
    public async Task GetFails_NothingIsWritten_RetriesAtMostThreeTimes()
    {
        var s = Setup("{" + Neighbors + "}");
        s.ThrowOnGet = new HttpRequestException("нет связи");
        for (var i = 0; i < 3; i++)
            (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.Failed);
        (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.NotApplicable, "после трёх неудач за запуск больше не пробуем");
        s.PatchBodies.Should().BeEmpty("не прочитали — не пишем");
    }

    [Fact]
    public async Task UnknownShapeOfKey_IsNotOverwritten()
    {
        var s = Setup("{" + Neighbors + ",\"ShiftAutoClose\":12}");
        (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.NotApplicable);
        s.PatchBodies.Should().BeEmpty();
        s.Doc["ShiftAutoClose"]!.GetValue<int>().Should().Be(12);
    }

    [Fact]
    public async Task ConditionsNotMet_NoRequestsAtAll()
    {
        var s = Setup("{" + Neighbors + "}", conditions: false);
        (await ServerShiftAutoClose.EnsureAsync()).Should().Be(ServerShiftAutoClose.Outcome.NotApplicable);
        s.Gets.Should().Be(0);
        s.PatchBodies.Should().BeEmpty();
    }

    // ── кто и когда пишет ────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, true, null, true)]    // владелец/админ, «Продуктовый», настройка по умолчанию (включена)
    [InlineData(true, true, true, true)]
    [InlineData(true, true, false, false)]  // владелец выключил автозакрытие 23:59 — серверную настройку не трогаем
    [InlineData(false, true, null, false)]  // кассир
    [InlineData(true, false, null, false)]  // другая сфера
    [InlineData(false, false, true, false)]
    public void ShouldDisable_OnlyOwnerOrAdmin_Grocery_WhenMidnightCloseNotOff(bool ownerOrAdmin, bool grocery, bool? preference, bool expected)
    {
        ServerShiftAutoClose.ShouldDisable(ownerOrAdmin, grocery, preference).Should().Be(expected);
    }
}
