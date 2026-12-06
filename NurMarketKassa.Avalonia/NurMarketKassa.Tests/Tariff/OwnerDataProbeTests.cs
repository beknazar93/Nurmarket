using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-04: убрать ярлык предлагаем только когда в данных программы владельца нет неотправленного и черновиков приёмки и это проверено надёжно.
/// Папки — временные; проверка их не меняет.</summary>
[Collection("ServerAddonsStatic")]
public sealed class OwnerDataProbeTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "owner-probe-" + Guid.NewGuid().ToString("N"));
    private string Owner => Path.Combine(_base, "NurMarketOwner");
    private string Shared => Path.Combine(_base, "NurMarketKassa");

    public OwnerDataProbeTests()
    {
        Directory.CreateDirectory(Owner);
        OwnerDataProbe.OwnerRootOverride = Owner;
        OwnerDataProbe.SharedRootOverride = Shared;
        OwnerDataProbe.OwnerRunningOverride = () => false;
    }

    public void Dispose()
    {
        OwnerDataProbe.OwnerRootOverride = null;
        OwnerDataProbe.SharedRootOverride = null;
        OwnerDataProbe.OwnerRunningOverride = null;
        try { Directory.Delete(_base, true); } catch (IOException) { }
    }

    private void Write(string name, string text, string? root = null)
    {
        var path = Path.Combine(root ?? Owner, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Snapshot() => string.Join("\n", Directory.GetFiles(Owner, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal)
        .Select(f => f + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))));

    private void Database(string status)
    {
        Directory.CreateDirectory(Path.Combine(Owner, "data"));
        using var connection = new SqliteConnection($"Data Source={Path.Combine(Owner, "data", "pos_local.db")};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE OfflineSales (sync_status TEXT, json_data TEXT); INSERT INTO OfflineSales VALUES ($s, '{}');";
        command.Parameters.AddWithValue("$s", status);
        command.ExecuteNonQuery();
    }

    [Fact]
    public void No_folder_or_empty_and_sent_data_is_clean_and_folder_is_not_changed()
    {
        OwnerDataProbe.Check().Should().Be(OwnerDataState.Clean);
        Database(OfflineSaleEntry.Synced);
        Write("offline_operations.json", "{\"Operations\":[]}");
        Write("loyalty-queue.json", "[]");
        Write("pending-stock-ops.json", "[{\"Status\":3}]");
        var before = Snapshot();
        OwnerDataProbe.Check().Should().Be(OwnerDataState.Clean);
        Snapshot().Should().Be(before);
        OwnerDataProbe.OwnerRootOverride = Path.Combine(_base, "missing");
        OwnerDataProbe.Check().Should().Be(OwnerDataState.Clean);
        Directory.Exists(Path.Combine(_base, "missing")).Should().BeFalse();
    }

    [Theory]
    [InlineData("offline_operations.json", "{\"Operations\":[{\"Status\":\"pending\"}]}")]
    [InlineData("background-receipts/queue.json", "[{\"Status\":\"Queued\"}]")]
    [InlineData("pending-products.json", "[{\"Status\":\"Queued\"}]")]
    [InlineData("pending-stock-ops.json", "[{\"Status\":0}]")]
    [InlineData("cash_history.json", "[{\"Id\":\"1\",\"Type\":\"withdrawal\"}]")]
    [InlineData("pending_shift_closes.json", "[{\"ShiftId\":\"s\"}]")]
    [InlineData("loyalty-queue.json", "[{}]")]
    [InlineData("pending_unknown_checkout.json", "{\"CartId\":\"x\"}")]
    public void Unsent_operations_block_the_offer(string file, string json)
    {
        Write(file, json);
        OwnerDataProbe.Check().Should().Be(OwnerDataState.Unsent);
    }

    [Fact]
    public void Unsent_sale_in_database_blocks_the_offer()
    {
        Database("pending");
        var before = Snapshot();
        OwnerDataProbe.Check().Should().Be(OwnerDataState.Unsent);
        Snapshot().Should().Be(before);
    }

    [Fact]
    public void Shared_journals_count_only_owner_entries()
    {
        Write("debt-payments/debt-payments-unknown.json", "[{\"Program\":\"kassa\"}]", Shared);
        Write("supplier-debts/supplier-debts.json", "[{\"Program\":\"owner\",\"Status\":\"done\"}]", Shared);
        OwnerDataProbe.Check().Should().Be(OwnerDataState.Clean);
        Write("supplier-debts/supplier-debts.json", "[{\"Program\":\"owner\",\"Status\":\"pending\"}]", Shared);
        OwnerDataProbe.Check().Should().Be(OwnerDataState.Unsent);
    }

    [Theory]
    [InlineData("receiving-draft/warehouse.json")]
    [InlineData("receiving-draft/held/purchases-20261204101010-0123abcd.json")]
    public void Receiving_draft_blocks_the_offer(string file)
    {
        Write(file, ReceivingDraftStore.Serialize(new ReceivingDraftFile { Lines = { new ReceivingDraftLine { ProductName = "x", Quantity = 2 } } }));
        OwnerDataProbe.Check().Should().Be(OwnerDataState.Draft);
    }

    [Theory]
    [InlineData("receiving-draft/warehouse.json", "{битый")]
    [InlineData("receiving-draft/purchases.json.bak", "{}")]
    [InlineData("offline_operations.json", "не json")]
    [InlineData("pending-products.json.pending", "[]")]
    [InlineData("background-receipts/queue.bad-1.json", "x")]
    [InlineData("data/pos_local.db", "это не база")]
    public void Doubtful_data_is_unverifiable(string file, string text)
    {
        Write(file, text);
        OwnerDataProbe.Check().Should().Be(OwnerDataState.Unverifiable);
    }

    [Fact]
    public void Running_owner_program_is_unverifiable()
    {
        OwnerDataProbe.OwnerRunningOverride = () => true;
        OwnerDataProbe.Check().Should().Be(OwnerDataState.Unverifiable);
    }
}
