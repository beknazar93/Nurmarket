using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Tests.Infrastructure;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Settings;

/// <summary>2026-12-26 (логи сервера, жалоба бэкенда п. 4): PATCH app-settings/nurmarket-kassa/ получал 413, 31 раз за день (пределы: 64 КБ на ключ, 256 КБ на документ).
/// Проверяем: ключ больше 64 КБ не отправляется (остальные уходят), тело больше 256 КБ — откладываются самые большие ключи; после 413 то же тело не повторяется,
/// а остальные ключи уходят без самого большого; о ключе сказано (событие PushProblem), локально ничего не удаляется.</summary>
[Collection("ServerFeatures")]
public sealed class SettingsPayloadTooLargeTests : IDisposable
{
    private readonly FakeNurCrmServer _fake = new();

    public void Dispose() => _fake.Dispose();

    private static KeyValuePair<string, string> Kv(string key, int chars) => new(key, JsonSerializer.Serialize(new string('a', chars)));

    private static readonly MethodInfo Patch = typeof(SettingsCloudSync).GetMethod("PatchAsync", BindingFlags.NonPublic | BindingFlags.Static)!;

    [Fact]
    public void Split_KeyOver64Kb_IsHeldBack_RestIsSent()
    {
        var (send, tooBig) = SettingsCloudSync.SplitBySize(new[] { Kv("Small", 100), Kv("HugeLayout", 70 * 1024) });

        send.Select(kv => kv.Key).Should().Equal("Small");
        tooBig.Should().ContainSingle().Which.Key.Should().Be("HugeLayout");
        tooBig[0].Bytes.Should().BeGreaterThan(SettingsCloudSync.MaxKeyBytes);
    }

    [Fact]
    public void Split_DocumentOver256Kb_DropsBiggestKeysUntilItFits()
    {
        var keys = new[] { Kv("A", 60 * 1024), Kv("B", 60 * 1024), Kv("C", 60 * 1024), Kv("D", 60 * 1024), Kv("E", 63 * 1024), Kv("tiny", 10) };

        var (send, tooBig) = SettingsCloudSync.SplitBySize(keys);

        send.Sum(kv => SettingsCloudSync.KeyBytes(kv.Key, kv.Value)).Should().BeLessThanOrEqualTo(SettingsCloudSync.MaxDocumentBytes);
        tooBig.Select(t => t.Key).Should().Equal("E");
        send.Select(kv => kv.Key).Should().Contain("tiny");
    }

    [Fact]
    public void PayloadHash_SameBody_SameHash()
    {
        var a = new System.Text.Json.Nodes.JsonObject { ["k"] = "v" };
        var b = new System.Text.Json.Nodes.JsonObject { ["k"] = "v" };
        SettingsCloudSync.PayloadHash("p", a).Should().Be(SettingsCloudSync.PayloadHash("p", b));
        SettingsCloudSync.PayloadHash("p", a).Should().NotBe(SettingsCloudSync.PayloadHash("q", a));
    }

    [Fact]
    public async Task OversizedKey_NotSent_OthersSent_AndReportedOnce()
    {
        var path = "api/main/app-settings/test-" + Guid.NewGuid().ToString("N")[..6] + "/";
        _fake.Json("PATCH", "/" + path, 200, "{}");
        var api = await LoggedInAsync(_fake);
        var problems = new List<string>();
        void OnProblem(string t) => problems.Add(t);
        SettingsCloudSync.PushProblem += OnProblem;
        try
        {
            var changed = new List<KeyValuePair<string, string>> { Kv("Small", 100), Kv("HugeLayout", 70 * 1024) };
            var ok = await (Task<bool>)Patch.Invoke(null, [api, path, changed])!;

            ok.Should().BeTrue();
            changed.Select(kv => kv.Key).Should().Equal(new[] { "Small" }, "большой ключ не считается отправленным — остаётся на компьютере");
            var body = Requests(_fake, "PATCH", path).Should().ContainSingle().Which.RequestMessage.Body!;
            body.Should().Contain("Small").And.NotContain("HugeLayout");
            problems.Should().ContainSingle().Which.Should().Contain("HugeLayout");

            var again = new List<KeyValuePair<string, string>> { Kv("Small", 101), Kv("HugeLayout", 70 * 1024) };
            await (Task<bool>)Patch.Invoke(null, [api, path, again])!;
            problems.Should().ContainSingle("о ключе говорим один раз за запуск");
        }
        finally
        {
            SettingsCloudSync.PushProblem -= OnProblem;
        }
    }

    [Fact]
    public async Task After413_SameBodyIsNotResent_RestGoesWithoutBiggestKey()
    {
        var path = "api/main/app-settings/test-" + Guid.NewGuid().ToString("N")[..6] + "/";
        _fake.Json("PATCH", "/" + path, 413, """{"detail":"Payload Too Large"}""");
        var api = await LoggedInAsync(_fake);

        var single = new List<KeyValuePair<string, string>> { Kv("Big", 40 * 1024) };
        (await (Task<bool>)Patch.Invoke(null, [api, path, single])!).Should().BeFalse();
        var afterFirst = Requests(_fake, "PATCH", path).Count;
        afterFirst.Should().Be(1);

        var same = new List<KeyValuePair<string, string>> { Kv("Big", 40 * 1024) };
        (await (Task<bool>)Patch.Invoke(null, [api, path, same])!).Should().BeFalse();
        Requests(_fake, "PATCH", path).Count.Should().Be(afterFirst, "то же тело после 413 больше не шлём");

        // другой адрес: два ключа, 413 — второй запрос уходит без самого большого
        var path2 = "api/main/app-settings/test-" + Guid.NewGuid().ToString("N")[..6] + "/";
        _fake.Json("PATCH", "/" + path2, 413, """{"detail":"Payload Too Large"}""");
        var two = new List<KeyValuePair<string, string>> { Kv("Big", 40 * 1024), Kv("Small", 10) };
        await (Task<bool>)Patch.Invoke(null, [api, path2, two])!;
        var reqs = Requests(_fake, "PATCH", path2);
        reqs.Should().HaveCount(2);
        reqs[1].RequestMessage.Body!.Should().Contain("Small").And.NotContain("Big");
    }
}
