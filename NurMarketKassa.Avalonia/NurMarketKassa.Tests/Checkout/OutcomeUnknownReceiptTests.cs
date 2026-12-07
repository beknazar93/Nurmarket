using System.Reflection;
using FluentAssertions;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.Tests.ServerAnswers2811;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-07 (аудит 07.12, дыра №1): чек «Требует проверки» бывает двух видов — «отклонён сервером» (точно НЕ проведён) и «исход неизвестен» (отправка начиналась, ответа нет: сервер мог провести).
/// Второй не прибавляет наличные к «Касса:» повторно, закрытие смены не утверждает «в Z не будет», а сверка по ключу повтора (GET idempotency/{key}) выясняет исход.</summary>
[Collection("ServerFeatures")]
public sealed class OutcomeUnknownReceiptTests : IDisposable
{
    private readonly FakeNurCrmServer _fake = new();
    private readonly string _shiftId = Guid.NewGuid().ToString();
    private readonly List<string> _ids = new();

    public void Dispose()
    {
        try { OfflineDatabase.RemoveIds(_ids); }
        catch (Exception) { }
        _fake.Dispose();
    }

    private OfflineSaleEntry Failed(Action<OfflineSaleEntry>? tweak = null, string cart = "")
    {
        var entry = new OfflineSaleEntry
        {
            PaymentMethod = "cash", CashReceived = "30", ShiftId = _shiftId, Status = OfflineSaleEntry.Failed, ReviewNeeded = true,
            CartJson = cart.Length > 0 ? cart : CartJson([("unk-" + Guid.NewGuid().ToString("N")[..8], 3, 10, 0)]),
        };
        tweak?.Invoke(entry);
        OfflineDatabase.Append(entry);
        _ids.Add(entry.Id);
        return entry;
    }

    [Fact]
    public void Classification_SeparatesRejected_FromOutcomeUnknown()
    {
        var rejected = new OfflineSaleEntry { Status = OfflineSaleEntry.Failed, ShiftId = "s" };
        var explicitUnknown = new OfflineSaleEntry { Status = OfflineSaleEntry.Failed, ShiftId = "s", OutcomeUnknown = true };
        // 2026-12-07 (ревью денег): следы отправки старого пути/пакета остаются и после ЯСНОГО отказа сервера — сами по себе «неизвестен» не значат
        var submitted = new OfflineSaleEntry { Status = OfflineSaleEntry.Failed, ShiftId = "s", CheckoutSubmittedAt = DateTimeOffset.Now };
        var cart = new OfflineSaleEntry { Status = OfflineSaleEntry.Failed, ShiftId = "s", SyncCartId = "cart-1" };
        var batch = new OfflineSaleEntry { Status = OfflineSaleEntry.Failed, ShiftId = "s", BatchCheckoutAttempted = true };
        var completed = new OfflineSaleEntry { Status = OfflineSaleEntry.Failed, ShiftId = "s", OutcomeUnknown = true, CheckoutCompleted = true };
        var closed = new OfflineSaleEntry { Status = OfflineSaleEntry.Failed, ShiftId = "s", OutcomeUnknown = true, ClosedWithoutSendAt = DateTimeOffset.Now };
        var pending = new OfflineSaleEntry { Status = OfflineSaleEntry.PendingSync, ShiftId = "s", OutcomeUnknown = true };

        OfflinePendingSalesStore.IsRejectedNotAccepted(rejected).Should().BeTrue("сервер ясно отказал — точно не проведён");
        OfflinePendingSalesStore.IsOutcomeUnknown(rejected).Should().BeFalse();
        OfflinePendingSalesStore.IsOutcomeUnknown(explicitUnknown).Should().BeTrue("явная отметка: исход реально не определён — сервер мог провести");
        OfflinePendingSalesStore.IsRejectedNotAccepted(explicitUnknown).Should().BeFalse("это не «отклонён сервером»");
        foreach (var e in new[] { submitted, cart, batch })
        {
            OfflinePendingSalesStore.IsOutcomeUnknown(e).Should().BeFalse("без явной отметки это ясный отказ: деньги в ящике, в остатке сервера их нет");
            OfflinePendingSalesStore.IsRejectedNotAccepted(e).Should().BeTrue();
            OfflinePendingSalesStore.HasSendMark(e).Should().BeTrue("но отметка отправки видна — в закрытии смены такой чек назван нейтрально");
        }
        OfflinePendingSalesStore.HasSendMark(rejected).Should().BeFalse();
        foreach (var e in new[] { completed, closed, pending })
        {
            OfflinePendingSalesStore.IsOutcomeUnknown(e).Should().BeFalse();
            OfflinePendingSalesStore.IsRejectedNotAccepted(e).Should().BeFalse();
        }
    }

    [Fact]
    public void DrawerCash_CountsRejected_ButNotOutcomeUnknown_SoItIsNotAddedTwice()
    {
        var rejected = Failed();
        var unknown = Failed(e => e.OutcomeUnknown = true);

        var cash = OfflineQueueCash.Snapshot(_shiftId).Cash;

        cash.Should().ContainKey(rejected.Id).WhoseValue.Should().Be(30m, "отклонённый чек — наличные в ящике, в остатке сервера их нет");
        cash.Should().NotContainKey(unknown.Id, "сервер мог уже провести чек — его наличные в остатке сервера есть, второй раз не прибавляем");
        OfflineQueueCash.NotInServerBalance(OfflineQueueCashSnapshot.Empty, _shiftId).Should().Be(30m);
    }

    [Fact]
    public void ShiftTotalsWithoutConnection_StillIncludeBoth_BecauseMoneyWasTaken()
    {
        Failed();
        Failed(e => e.OutcomeUnknown = true);

        var local = LocalShiftTotals.Compute(_shiftId, null);

        local.Should().NotBeNull();
        local!.CashSales.Should().Be(60m);
        local.SalesCount.Should().Be(2);
    }

    [Fact]
    public void CloseSummary_NamesUnknownSeparately_AndDoesNotClaimTheyAreMissingFromZ()
    {
        Failed();
        Failed(e => e.OutcomeUnknown = true);
        Failed(e => e.OutcomeUnknown = true);
        Failed(e => e.CheckoutSubmittedAt = DateTimeOffset.Now);

        var summary = RejectedReceiptsSummary.ForShift(_shiftId);

        summary.Count.Should().Be(2, "чистый отказ и отказ со следами отправки");
        summary.MarkedCount.Should().Be(1);
        summary.UnknownCount.Should().Be(2);
        summary.UnknownCash.Should().Be(60m);
        summary.Any.Should().BeTrue();
        var phrase = RejectedReceiptsSummary.Phrase(summary);
        phrase.Should().Contain("неизвестным исходом").And.Contain("60.00").And.Contain("Проведён на сервере", "текст ведёт на «Проведён на сервере», а не «Закрыть без отправки»");
        phrase.Should().Contain("отправка начиналась", "отказ со следами отправки назван нейтрально");
        phrase.Should().NotContain("«Закрыть без отправки»");
        RejectedReceiptsSummary.Phrase(new RejectedReceiptsSummary.Result(1, 30m, 30m, MarkedCount: 1, MarkedTotal: 30m, MarkedCash: 30m))
            .Should().NotContain("в отчёте Z этих продаж не будет", "про чек со следами отправки не обещаем «в Z не будет»");
        var onlyUnknown = RejectedReceiptsSummary.Phrase(new RejectedReceiptsSummary.Result(0, 0, 0, 2, 60m, 60m));
        onlyUnknown.Should().NotContain("в отчёте Z этих продаж не будет", "про «возможно проведён» нельзя утверждать, что его нет в Z");
        RejectedReceiptsSummary.Phrase(new RejectedReceiptsSummary.Result(1, 30m, 30m)).Should().Contain("в отчёте Z этих продаж не будет", "про отклонённый — как раньше");
        RejectedReceiptsSummary.ForShift("other-shift").Any.Should().BeFalse();
    }

    [Fact]
    public void MarkFailed_WithOutcomeUnknown_SetsFlag_AndRetryClearsIt()
    {
        var entry = Failed(e => { e.Status = OfflineSaleEntry.Syncing; e.ReviewNeeded = false; });

        OfflinePendingSalesStore.MarkFailed(entry.Id, "тест: ответ потерян", retryable: false, outcomeUnknown: true);
        OfflinePendingSalesStore.TryGetById(entry.Id)!.OutcomeUnknown.Should().BeTrue();
        OfflinePendingSalesStore.IsOutcomeUnknown(OfflinePendingSalesStore.TryGetById(entry.Id)!).Should().BeTrue();

        OfflinePendingSalesStore.RequeueFailedById(entry.Id).Should().BeTrue();
        var back = OfflinePendingSalesStore.TryGetById(entry.Id)!;
        back.Status.Should().Be(OfflineSaleEntry.PendingSync);
        back.OutcomeUnknown.Should().BeFalse("повтор тем же ключом сам выяснит исход");
    }

    private async Task<SyncService> SyncAsync()
    {
        var api = await LoggedInAsync(_fake);
        return new SyncService(new SalesApiService(api), DispatchProxy.Create<IAuthApiService, CheckoutIdempotencyTests.AuthOnlineStub>(), null!, null!, null!, null!);
    }

    [Fact]
    public async Task Reconcile_KeyFoundOnServer_ClosesTheReceipt_WithoutResending()
    {
        _fake.Server.Given(Request.Create().WithPath("/api/main/idempotency/*").UsingMethod("GET")).RespondWith(
            Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json")
                .WithBody("{\"found\":true,\"state\":\"done\",\"status_code\":200,\"endpoint\":\"POST /main/pos/checkout/\"}"));
        var entry = Failed(e => { e.OutcomeUnknown = true; e.QuickCheckoutAttempted = true; }, cart: "{}");
        using var sync = await SyncAsync();

        await sync.ReconcileOutcomeUnknownAsync(CancellationToken.None);

        OfflinePendingSalesStore.TryGetById(entry.Id).Should().BeNull("сервер по ключу уже провёл продажу — чек закрыт и снят с очереди, наличные не считаются дважды");
        OfflineQueueCash.Snapshot(_shiftId).Cash.Should().NotContainKey(entry.Id);
        _fake.Server.LogEntries.Count(l => l.RequestMessage.Path.Contains("/pos/checkout", StringComparison.OrdinalIgnoreCase)).Should().Be(0, "повторно на сервер чек не отправляется");
    }

    [Fact]
    public async Task Reconcile_KeyNotFound_IsNotFinal_AfterConflict_ItStaysUnknown_WithHonestNote()
    {
        _fake.Server.Given(Request.Create().WithPath("/api/main/idempotency/*").UsingMethod("GET")).RespondWith(
            Response.Create().WithStatusCode(404).WithHeader("Content-Type", "application/json").WithBody("{\"found\":false,\"code\":\"idempotency_key_not_found\"}"));
        var entry = Failed(e => { e.OutcomeUnknown = true; e.QuickCheckoutAttempted = true; e.LastError = CheckoutIdempotency.ConflictReviewText(); });
        using var sync = await SyncAsync();

        await sync.ReconcileOutcomeUnknownAsync(CancellationToken.None);

        var after = OfflinePendingSalesStore.TryGetById(entry.Id)!;
        after.Status.Should().Be(OfflineSaleEntry.Failed);
        OfflinePendingSalesStore.IsOutcomeUnknown(after).Should().BeTrue("ключ после 409 мог не сохраниться — «ключа нет» не доказывает, что продажи нет");
        OfflineQueueCash.Snapshot(_shiftId).Cash.Should().NotContainKey(entry.Id, "наличные неизвестного чека не прибавляются");
        after.OutcomeCheckedAt.Should().NotBeNull();
        after.LastError.Should().Contain("[key not found]").And.Contain("Проведён на сервере");
        var calls = _fake.Server.LogEntries.Count(l => l.RequestMessage.Path.Contains("/idempotency/", StringComparison.OrdinalIgnoreCase));

        await sync.ReconcileOutcomeUnknownAsync(CancellationToken.None); // сразу же второй раз — сервер заново не спрашиваем, текст не дублируем

        _fake.Server.LogEntries.Count(l => l.RequestMessage.Path.Contains("/idempotency/", StringComparison.OrdinalIgnoreCase)).Should().Be(calls);
        OfflinePendingSalesStore.TryGetById(entry.Id)!.LastError!.Split("[key not found]").Length.Should().Be(2);
    }

    [Fact]
    public async Task Reconcile_StoredServerRefusal_TurnsItIntoARejectedReceipt_ThatCountsInTheDrawer()
    {
        _fake.Server.Given(Request.Create().WithPath("/api/main/idempotency/*").UsingMethod("GET")).RespondWith(
            Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"found\":true,\"state\":\"done\",\"status_code\":400,\"endpoint\":\"POST /main/pos/checkout/\"}"));
        var entry = Failed(e => { e.OutcomeUnknown = true; e.QuickCheckoutAttempted = true; });
        using var sync = await SyncAsync();

        await sync.ReconcileOutcomeUnknownAsync(CancellationToken.None);

        var after = OfflinePendingSalesStore.TryGetById(entry.Id)!;
        OfflinePendingSalesStore.IsOutcomeUnknown(after).Should().BeFalse("сервер сохранил отказ по ключу — исход известен");
        OfflinePendingSalesStore.IsRejectedNotAccepted(after).Should().BeTrue();
        OfflineQueueCash.Snapshot(_shiftId).Cash.Should().ContainKey(entry.Id);
    }

    [Fact]
    public async Task Reconcile_KeyFound_TakesSaleNumberFromTheRecord_AndMapsItForReturns()
    {
        _fake.Server.Given(Request.Create().WithPath("/api/main/idempotency/*").UsingMethod("GET")).RespondWith(
            Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json")
                .WithBody("{\"found\":true,\"state\":\"done\",\"status_code\":201,\"endpoint\":\"POST /main/pos/checkout/\",\"response\":{\"sale\":{\"id\":\"sale-777\"}}}"));
        var entry = Failed(e => { e.OutcomeUnknown = true; e.QuickCheckoutAttempted = true; }, cart: "{}");
        using var sync = await SyncAsync();

        await sync.ReconcileOutcomeUnknownAsync(CancellationToken.None);

        OfflinePendingSalesStore.TryGetById(entry.Id).Should().BeNull();
        OfflineOperationsStore.ServerIdOf(entry.Id).Should().Be("sale-777", "номер продажи — из записи ключа: баллы, привязки и возвраты идут по нему");
    }

    [Fact]
    public void SaleIdIsReadFromTheKnownShapes_AndNullWhenAbsent()
    {
        static string? Read(string json) { using var d = System.Text.Json.JsonDocument.Parse(json); return SalesApiService.ReadSaleId(d.RootElement); }
        Read("{\"found\":true,\"sale_id\":\"s1\"}").Should().Be("s1");
        Read("{\"found\":true,\"response\":{\"id\":\"s2\"}}").Should().Be("s2");
        Read("{\"found\":true,\"result\":{\"sale\":{\"id\":\"s3\"}}}").Should().Be("s3");
        Read("{\"found\":true,\"state\":\"done\"}").Should().BeNull();
    }

    [Fact]
    public async Task Reconcile_NoAnswer_LeavesItUnknown_AndLegacyPathReceiptsAreNotReconciledByThisKey()
    {
        _fake.Server.Given(Request.Create().WithPath("/api/main/idempotency/*").UsingMethod("GET")).RespondWith(Response.Create().WithStatusCode(500));
        var quick = Failed(e => { e.OutcomeUnknown = true; e.QuickCheckoutAttempted = true; });
        var legacy = Failed(e => { e.OutcomeUnknown = true; e.CheckoutSubmittedAt = DateTimeOffset.Now; e.SyncCartId = "cart-x"; });
        using var sync = await SyncAsync();

        await sync.ReconcileOutcomeUnknownAsync(CancellationToken.None);

        OfflinePendingSalesStore.IsOutcomeUnknown(OfflinePendingSalesStore.TryGetById(quick.Id)!).Should().BeTrue("ответа нет — остаётся «неизвестен»");
        OfflinePendingSalesStore.IsOutcomeUnknown(OfflinePendingSalesStore.TryGetById(legacy.Id)!).Should().BeTrue("у старого пути ключ другой — сверкой по ключу чека не решается");
        _fake.Server.LogEntries.Count(l => l.RequestMessage.Path.Contains("/idempotency/", StringComparison.OrdinalIgnoreCase)).Should().Be(1, "по старому пути запрос не шлётся");
    }
    // ---------------------------------------------------------------- 2026-12-07: ревью денег

    [Fact]
    public void ClearServerRefusal_ResetsTheMark_RealUndeterminedOutcome_SetsIt()
    {
        var entry = Failed(e => { e.Status = OfflineSaleEntry.Syncing; e.ReviewNeeded = false; e.OutcomeUnknown = true; e.CheckoutSubmittedAt = DateTimeOffset.Now; });

        OfflinePendingSalesStore.MarkFailed(entry.Id, "400 корзина не оплачена", retryable: false); // ясный отказ сервера

        var refused = OfflinePendingSalesStore.TryGetById(entry.Id)!;
        refused.OutcomeUnknown.Should().BeFalse("явный отказ снимает отметку, хотя след отправки (CheckoutSubmittedAt) остался");
        OfflinePendingSalesStore.IsRejectedNotAccepted(refused).Should().BeTrue();
        OfflineQueueCash.Snapshot(_shiftId).Cash.Should().ContainKey(entry.Id, "наличные отклонённого чека — в ящике");

        OfflinePendingSalesStore.MarkFailed(entry.Id, "ответа нет", retryable: false, outcomeUnknown: true);
        OfflinePendingSalesStore.IsOutcomeUnknown(OfflinePendingSalesStore.TryGetById(entry.Id)!).Should().BeTrue();
    }

    [Fact]
    public void MarkPostedOnServer_RemovesTheReceipt_KeepsPoints_AndIsNotCloseWithoutSending()
    {
        var posted = Failed(e => e.OutcomeUnknown = true);
        var closed = Failed(e => e.OutcomeUnknown = true);

        OfflinePendingSalesStore.MarkPostedOnServer(posted.Id, "sale-55", "сверено с сайтом").Should().BeTrue();
        OfflinePendingSalesStore.CloseWithoutSending(closed.Id, "продажи нет").Should().BeTrue();

        OfflinePendingSalesStore.TryGetById(posted.Id).Should().BeNull("как у принятого чека — запись снята с очереди");
        OfflineQueueCash.Snapshot(_shiftId).Cash.Should().BeEmpty("наличные проведённого чека уже в остатке сервера, не прибавляются");
        OfflineOperationsStore.ServerIdOf(posted.Id).Should().Be("sale-55", "номер продажи записан: баллы и привязки переносятся на него");
        QueuedSaleRef.IsDiscarded(QueuedSaleRef.Of(posted.Id)).Should().BeFalse("баллы по проведённому чеку не снимаются и уходят на сервер");
        QueuedSaleRef.IsDiscarded(QueuedSaleRef.Of(closed.Id)).Should().BeTrue("«Закрыть без отправки» — наоборот: продажи нет, начисление не уходит");
        RejectedReceiptsSummary.ForShift(_shiftId).Any.Should().BeFalse();
    }

    [Fact]
    public void MarkPostedOnServer_WithoutNumber_StillClosesAsSynced_AndRefusesWrongStates()
    {
        var entry = Failed(e => e.OutcomeUnknown = true);
        var pending = Failed(e => e.Status = OfflineSaleEntry.PendingSync);

        OfflinePendingSalesStore.MarkPostedOnServer(pending.Id, null, "x").Should().BeFalse("ждущий чек в очереди не трогаем");
        OfflinePendingSalesStore.MarkPostedOnServer(entry.Id, null, "сверено").Should().BeTrue();

        OfflinePendingSalesStore.TryGetById(entry.Id).Should().BeNull();
        OfflineOperationsStore.ServerIdOf(entry.Id).Should().Be("", "сервер номер не вернул — привязки закрываются без номера, баллы остаются");
        OfflinePendingSalesStore.MarkPostedOnServer("нет-такого", null, "x").Should().BeFalse();
    }

    [Fact]
    public void Migration_OldIdempotencyConflictRecords_BecomeUnknown_OtherRefusalsStayRejected()
    {
        var conflict = Failed(e => e.LastError = CheckoutIdempotency.ConflictReviewText());
        var plain = Failed(e => e.LastError = "400 нет такого товара");
        var alreadyClosed = Failed(e => { e.LastError = CheckoutIdempotency.ConflictReviewText(); e.CheckoutCompleted = true; });

        OfflinePendingSalesStore.MigrateOutcomeUnknown().Should().BeGreaterThanOrEqualTo(1);

        OfflinePendingSalesStore.IsOutcomeUnknown(OfflinePendingSalesStore.TryGetById(conflict.Id)!).Should().BeTrue("409 idempotency_conflict до обновления — первая отправка могла пройти");
        OfflineQueueCash.Snapshot(_shiftId).Cash.Should().NotContainKey(conflict.Id);
        OfflinePendingSalesStore.IsRejectedNotAccepted(OfflinePendingSalesStore.TryGetById(plain.Id)!).Should().BeTrue("обычный отказ — консервативно «отклонён»");
        OfflinePendingSalesStore.TryGetById(alreadyClosed.Id)!.OutcomeUnknown.Should().BeFalse("проведённый чек не трогаем");
        OfflinePendingSalesStore.MigrateOutcomeUnknown().Should().Be(0, "повторный запуск ничего не меняет");
    }

    [Fact]
    public void UnknownReceipt_StaysVisibleInFailedCounter_ForTheNextLoginAfterAutoClose()
    {
        var before = OfflinePendingSalesStore.FailedCount;
        Failed(e => e.OutcomeUnknown = true);

        OfflinePendingSalesStore.FailedCount.Should().Be(before + 1, "счётчик «Ошибок»/«Некорректные чеки» в шапке и меню считает и неизвестные — на следующем входе он виден");
        RejectedReceiptsSummary.Phrase(RejectedReceiptsSummary.ForShift(_shiftId)).Should().Contain("неизвестным исходом", "то же предупреждение читает автозакрытие смены (плашка)");
    }
}
