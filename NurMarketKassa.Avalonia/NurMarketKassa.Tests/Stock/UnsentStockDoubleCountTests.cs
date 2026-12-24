using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-23 (жалоба клиента «когда остаётся последняя штука — „нет в наличии“»): перечитывание остатка «сервер минус неотправленные чеки»
/// не должно вычитать чек, который сервер уже провёл (CheckoutCompleted) или который прямо сейчас отправляется (Syncing), — иначе продажа вычиталась дважды
/// и касса блокировала последние штуки. Тесты — на временной папке данных (tools/qa/test-safe.ps1).</summary>
[Collection("Outbox")]
public sealed class UnsentStockDoubleCountTests : IDisposable
{
    private readonly List<string> _ids = new();

    public void Dispose()
    {
        try { OfflineDatabase.RemoveIds(_ids); } catch (Exception) { /* временная база */ }
    }

    private OfflineSaleEntry Add(string productId, double qty)
    {
        var e = new OfflineSaleEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            PaymentMethod = "cash",
            CashReceived = "100",
            CartJson = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["product_id"] = productId, ["product_name"] = "Пирожок", ["quantity"] = qty, ["unit_price"] = 30.0 }) }.ToJsonString(),
            CreatedAt = DateTimeOffset.Now,
        };
        OfflinePendingSalesStore.Append(e);
        _ids.Add(e.Id);
        return e;
    }

    [Fact]
    public void QueuedReceipt_NotYetSent_IsSubtracted()
    {
        var pid = Guid.NewGuid().ToString();
        Add(pid, 2);
        FeedStockGuard.UnsentQuantity(pid).Should().Be(2, "сервер о чеке ещё не знает");
        FeedStockGuard.IsSendingNow(pid).Should().BeFalse();
    }

    [Fact]
    public void ReceiptAlreadyPostedOnServer_IsNotSubtractedTwice()
    {
        var pid = Guid.NewGuid().ToString();
        var e = Add(pid, 2);
        OfflinePendingSalesStore.MarkSyncing(e.Id).Should().BeTrue();
        OfflinePendingSalesStore.Update(e.Id, x => x.CheckoutCompleted = true); // ответ сервера получен, запись ещё не закрыта

        FeedStockGuard.UnsentQuantity(pid).Should().Be(0, "продажа уже в серверном остатке — второй раз её не вычитаем");
    }

    [Fact]
    public void ReceiptBeingSent_HoldsServerStockReread()
    {
        var pid = Guid.NewGuid().ToString();
        var e = Add(pid, 2);
        OfflinePendingSalesStore.MarkSyncing(e.Id).Should().BeTrue();

        FeedStockGuard.IsSendingNow(pid).Should().BeTrue();
        FeedStockGuard.IsHeldByLocalActivity(pid).Should().BeTrue("пока чек отправляется, серверный остаток мог уже включать его — перечитывание ждёт");
        FeedStockGuard.IsSendingNow(Guid.NewGuid().ToString()).Should().BeFalse("чужой товар не держим");
    }
}
