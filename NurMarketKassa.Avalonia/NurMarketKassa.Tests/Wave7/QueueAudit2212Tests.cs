using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Wave7;

/// <summary>2026-12-22 (независимый аудит №2): Б-1 — «Очистить неотправленные чеки» и фоновая досылка не гоняются (запись перечитывается под замком, очистка ждёт проход очереди,
/// только что отправленный чек не очищается); Б-2 — неотправленные возвраты и оплаты долга смены видны при закрытии смены; О-1 — битая запись очереди в карантине, остальные читаются.
/// Тесты — на временной папке данных (tools/qa/test-safe.ps1), свои записи с уникальными id.</summary>
[Collection("Outbox")]
public sealed class QueueAudit2212Tests : IDisposable
{
    private static readonly OutboxAccess Admin = new(true, "Владелец");
    private readonly Action<string> _oldAudit = OutboxService.Audit;
    private readonly List<string> _ids = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nm-audit2212-" + Guid.NewGuid().ToString("N"));
    private readonly string _opsFile = Path.Combine(Path.GetTempPath(), "nm-audit2212-ops-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly string _oldOpsFile = OfflineOperationsStore.FilePath;

    public QueueAudit2212Tests()
    {
        OutboxService.Audit = _ => { };
        UnsentReceiptsCleaner.QueuePause = _ => (false, null);
        OfflineOperationsStore.FilePath = _opsFile;
    }

    public void Dispose()
    {
        OutboxService.Audit = _oldAudit;
        UnsentReceiptsCleaner.QueuePause = UnsentReceiptsCleaner.DefaultQueuePause;
        UnsentReceiptsCleaner.QueuePauseWait = TimeSpan.FromSeconds(45);
        OfflineOperationsStore.FilePath = _oldOpsFile;
        try { OfflineDatabase.RemoveIds(_ids); } catch (Exception) { /* временная база */ }
        try { File.Delete(_opsFile); } catch (IOException) { /* временный файл */ }
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { /* временная папка */ }
    }

    private OfflineSaleEntry Add(string status = OfflineSaleEntry.PendingSync, Action<OfflineSaleEntry>? tune = null)
    {
        var e = new OfflineSaleEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            PaymentMethod = "cash",
            CashReceived = "100",
            CartJson = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["product_id"] = Guid.NewGuid().ToString(), ["product_name"] = "Хлеб", ["quantity"] = 2, ["unit_price"] = 30.0 }) }.ToJsonString(),
            CreatedAt = DateTimeOffset.Now.AddDays(-2),
            Status = status,
        };
        tune?.Invoke(e);
        OfflinePendingSalesStore.Append(e);
        _ids.Add(e.Id);
        return e;
    }

    // ------------------------------------------------------------------ Б-1

    [Fact]
    public void B1_ReceiptClearedAfterTheQueueSnapshot_IsNotTakenForSending()
    {
        var e = Add();
        var snapshot = OfflinePendingSalesStore.LoadPendingForSync().Single(x => x.Id == e.Id); // проход очереди взял снимок

        OfflinePendingSalesStore.CloseUnsentWithoutSending(e.Id, "очищено").Should().BeTrue(); // админ очистил чек, пока проход шёл

        OfflinePendingSalesStore.MarkSyncing(snapshot.Id).Should().BeFalse("запись перечитана под замком: чек очищен — на сервер не уходит");
        OfflinePendingSalesStore.TryClaimForSend(snapshot.Id, x => x.BatchCheckoutAttempted = true).Should().BeFalse("и в пакет не берётся");
        var after = OfflinePendingSalesStore.TryGetById(e.Id)!;
        after.Status.Should().Be(OfflineSaleEntry.Synced, "отметка «Отправляется» не легла поверх «закрыт без отправки»");
        after.ClosedWithoutSendAt.Should().NotBeNull();
        after.BatchCheckoutAttempted.Should().BeFalse();
    }

    [Fact]
    public void B1_PendingReceipt_IsClaimed_AndMarkedWithTheAttemptTime()
    {
        var e = Add();
        OfflinePendingSalesStore.MarkSyncing(e.Id).Should().BeTrue();
        var after = OfflinePendingSalesStore.TryGetById(e.Id)!;
        after.Status.Should().Be(OfflineSaleEntry.Syncing);
        after.LastAttemptAt.Should().NotBeNull();
        OfflinePendingSalesStore.TryClaimForSend("нет-такого-" + Guid.NewGuid(), _ => { }).Should().BeFalse();
    }

    [Fact]
    public void B1_ReceiptBeingSentRightNow_IsNotCleared()
    {
        var syncing = Add(OfflineSaleEntry.Syncing);
        var justBatched = Add(tune: x => { x.BatchCheckoutAttempted = true; x.LastAttemptAt = DateTimeOffset.Now.AddSeconds(-30); });
        var oldBatch = Add(tune: x => { x.BatchCheckoutAttempted = true; x.LastAttemptAt = DateTimeOffset.Now.AddMinutes(-30); });
        var free = Add();

        var r = UnsentReceiptsCleaner.Clear(new[] { syncing.Id, justBatched.Id, oldBatch.Id, free.Id }, Admin, true, "Владелец", _root);

        r.Cleared.Should().Be(2);
        OfflinePendingSalesStore.TryGetById(syncing.Id)!.ClosedWithoutSendAt.Should().BeNull("«Отправляется» не трогаем");
        OfflinePendingSalesStore.TryGetById(justBatched.Id)!.ClosedWithoutSendAt.Should().BeNull("пакет ушёл 30 с назад — ответ мог не дойти, продажа могла провестись");
        OfflinePendingSalesStore.TryGetById(oldBatch.Id)!.ClosedWithoutSendAt.Should().NotBeNull("давняя попытка — решает руководитель, как раньше");
        OfflinePendingSalesStore.TryGetById(free.Id)!.ClosedWithoutSendAt.Should().NotBeNull();
    }

    [Fact]
    public void B1_Clear_WaitsForTheQueuePass_AndTouchesNothingIfItDoesNotEnd()
    {
        var e = Add();
        using var gate = new SemaphoreSlim(1, 1);
        UnsentReceiptsCleaner.QueuePause = wait => gate.Wait(wait) ? (true, new Releaser(gate)) : (true, null);
        UnsentReceiptsCleaner.QueuePauseWait = TimeSpan.FromMilliseconds(200);

        gate.Wait(); // проход очереди идёт и не заканчивается
        var busy = UnsentReceiptsCleaner.Clear(new[] { e.Id }, Admin, true, "Владелец", _root);
        busy.Outcome.Should().Be(UnsentClearOutcome.QueueBusy); // 2026-12-24 (аудит №9, У-2): свой исход «идёт отправка» вместо «нечего очищать»
        busy.Message.Should().Be(UnsentReceiptsCleaner.Texts.QueueBusy);
        OfflinePendingSalesStore.TryGetById(e.Id)!.ClosedWithoutSendAt.Should().BeNull("проход не кончился — чек не тронут");
        Directory.Exists(_root).Should().BeFalse("и копия не писалась");

        // проход кончится через 100 мс — очистка его дождётся и выполнится, замок после неё свободен
        UnsentReceiptsCleaner.QueuePauseWait = TimeSpan.FromSeconds(10);
        _ = Task.Run(async () => { await Task.Delay(100); gate.Release(); });
        var done = UnsentReceiptsCleaner.Clear(new[] { e.Id }, Admin, true, "Владелец", _root);
        done.Done.Should().BeTrue(done.Message);
        gate.CurrentCount.Should().Be(1, "очистка отпустила замок прохода");
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    // ------------------------------------------------------------------ Б-2

    [Fact]
    public void B2_UnsentRefundsAndDebtPayments_OfTheShift_AreCounted()
    {
        var shift = "sh-" + Guid.NewGuid().ToString("N");
        OfflineOperationsStore.Add(new OfflineOperationEntry { Kind = OfflineOperationEntry.KindRefund, ShiftId = shift, Cash = 50m, Amount = 50m });
        OfflineOperationsStore.Add(new OfflineOperationEntry { Kind = OfflineOperationEntry.KindDebtPayment, ShiftId = shift, Method = "cash", Amount = 70m, Status = OfflineOperationEntry.Syncing });
        OfflineOperationsStore.Add(new OfflineOperationEntry { Kind = OfflineOperationEntry.KindRefund, ShiftId = shift, Amount = 10m, Status = OfflineOperationEntry.Synced, SyncedAt = DateTimeOffset.Now });
        OfflineOperationsStore.Add(new OfflineOperationEntry { Kind = OfflineOperationEntry.KindRefund, ShiftId = "другая", Amount = 10m });

        OfflineOperationsStore.PendingCountForShift(shift).Should().Be(2, "возврат и оплата долга этой смены ещё не на сервере; отправленная и чужая смена не считаются");
        OfflineOperationsStore.PendingCountForShift(null).Should().Be(0);
    }

    // ------------------------------------------------------------------ О-1

    [Fact]
    public void O1_BrokenQueueRow_IsQuarantined_OthersAreStillRead_AndItStaysInTheDatabase()
    {
        var good = Add();
        var brokenId = "broken-" + Guid.NewGuid().ToString("N");
        _ids.Add(brokenId);
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = OfflineDatabase.DatabasePath }.ToString()))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO OfflineSales (id, created_at, receipt_number, json_data, sync_status, is_synced) VALUES ($id, $at, '', '{ это не json', $st, 0);";
            cmd.Parameters.AddWithValue("$id", brokenId);
            cmd.Parameters.AddWithValue("$at", DateTimeOffset.Now.AddDays(-3).ToString("O"));
            cmd.Parameters.AddWithValue("$st", OfflineSaleEntry.PendingSync);
            cmd.ExecuteNonQuery();
        }

        var pending = OfflinePendingSalesStore.LoadPendingForSync();
        pending.Should().Contain(x => x.Id == good.Id, "одна нечитаемая запись не роняет всю очередь");
        pending.Should().NotContain(x => x.Id == brokenId);
        OfflinePendingSalesStore.TryGetById(brokenId).Should().BeNull();
        OfflineDatabase.LoadAllExceptStatus(OfflineSaleEntry.Synced).Should().Contain(x => x.Id == good.Id);
        DatabaseService.BrokenOfflineSaleCount.Should().BeGreaterThan(0);

        // Строка не удалена и не переписана — остаётся в базе для разбора.
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = OfflineDatabase.DatabasePath }.ToString()))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT json_data FROM OfflineSales WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", brokenId);
            (cmd.ExecuteScalar() as string).Should().Be("{ это не json");
        }
    }
}
