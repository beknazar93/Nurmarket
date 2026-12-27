using FluentAssertions;
using NurMarketKassa.Services.Finance;

namespace NurMarketKassa.Tests.Modules;

/// <summary>2026-12-28 (аудит денег/остатков, п. 3): незавершённый перевод денег хранится в файле — после перезапуска повтор идёт тем же ключом;
/// ответ сервера его очищает; чужой пользователь не берёт; старше суток — забывается.</summary>
[Collection("ServerAddonsStatic")]
public sealed class CashTransferUnfinishedStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-transfer-unfinished-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = new(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc);

    public CashTransferUnfinishedStoreTests()
    {
        CashTransferUnfinishedStore.PathOverride = Path.Combine(_dir, "cash_transfer_unfinished.json");
        CashTransferUnfinishedStore.NowOverride = () => _now;
    }

    public void Dispose()
    {
        CashTransferUnfinishedStore.PathOverride = null;
        CashTransferUnfinishedStore.NowOverride = null;
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static readonly CashTransferRequest Req = new("cb-1", "safe-1", 5000.50m, "инкассация", "sh-1", null, false);

    [Fact]
    public void SavedTransfer_LoadsWithSameKeyAndRequest()
    {
        CashTransferUnfinishedStore.Save("key-1", Req, "user-1");
        var got = CashTransferUnfinishedStore.TryLoad("user-1");
        got.Should().NotBeNull();
        got!.Value.Key.Should().Be("key-1");
        got.Value.Request.Should().Be(Req);
    }

    [Fact]
    public void Resume_KeepsKeyAndLocksFields()
    {
        var a = CashTransferAttempt.Resume("key-1", Req, () => "fresh");
        a.Key.Should().Be("key-1", "повтор после перезапуска — тем же ключом");
        a.Locked.Should().BeTrue();
        a.Pending.Should().Be(Req);
        a.OnRejected();
        a.Key.Should().Be("fresh", "явный отказ — следующая попытка новым ключом");
    }

    [Fact]
    public void OtherUser_DoesNotSeeIt()
    {
        CashTransferUnfinishedStore.Save("key-1", Req, "user-1");
        CashTransferUnfinishedStore.TryLoad("user-2").Should().BeNull();
        CashTransferUnfinishedStore.TryLoad("user-1").Should().NotBeNull("чужой вход запись не удаляет");
    }

    [Fact]
    public void Clear_OnlyByTheSameKey()
    {
        CashTransferUnfinishedStore.Save("key-2", Req, "user-1");
        CashTransferUnfinishedStore.Clear("key-1");
        CashTransferUnfinishedStore.TryLoad("user-1").Should().NotBeNull("в файле уже другой перевод — не трогаем");
        CashTransferUnfinishedStore.Clear("key-2");
        CashTransferUnfinishedStore.TryLoad("user-1").Should().BeNull();
        File.Exists(CashTransferUnfinishedStore.PathOverride!).Should().BeFalse();
    }

    [Fact]
    public void OlderThanTtl_IsForgotten()
    {
        CashTransferUnfinishedStore.Save("key-1", Req, "user-1");
        _now += CashTransferUnfinishedStore.Ttl - TimeSpan.FromMinutes(1);
        CashTransferUnfinishedStore.TryLoad("user-1").Should().NotBeNull();
        _now += TimeSpan.FromMinutes(2);
        CashTransferUnfinishedStore.TryLoad("user-1").Should().BeNull();
        File.Exists(CashTransferUnfinishedStore.PathOverride!).Should().BeFalse("просроченный перевод удалён");
    }

    [Fact]
    public void BrokenOrMissingFile_IsNull()
    {
        CashTransferUnfinishedStore.TryLoad("user-1").Should().BeNull();
        Directory.CreateDirectory(_dir);
        File.WriteAllText(CashTransferUnfinishedStore.PathOverride!, "{не json");
        CashTransferUnfinishedStore.TryLoad("user-1").Should().BeNull();
    }
}
