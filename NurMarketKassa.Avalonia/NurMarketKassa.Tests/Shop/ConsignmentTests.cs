using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-06 (ТЗ «склад лучше UMAG», волна 5): консигнация — FIFO по приходам, расчёт «продано / к начислению / непроданное», метка, начисление долга за проданное
/// (один раз, повтор с той же меткой и суммой, журнал записывается ДО денег), возврат непроданного (ключ повтора, обрыв ответа), права и закрытые состояния.
/// Сервер подменён (FakeGateway); журнал закупок — в памяти или во временной папке.</summary>
[Collection("PurchasesStoreStatic")]
public sealed class ConsignmentTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 10, 0, 0);

    // ------------------------------------------------------------------ подставной сервер

    private sealed class SrvLine
    {
        public string Id = "";
        public string Pid = "";
        public double Qty;
        public double Price;
        public double Returned;
    }

    private sealed class SrvReceipt
    {
        public string Id = "";
        public DateTime At;
        public string Comment = ConsignmentRules.Marker;
        public List<SrvLine> Lines = new();
    }

    private sealed class FakeGateway : IConsignmentGateway
    {
        public readonly Dictionary<string, SrvReceipt> Receipts = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<ConsignmentSaleEvent>> Sales = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> SalesUnreadable = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<SupplierDebtRequest> DebtCalls = new();
        public readonly List<(string Supplier, IDictionary<string, object?> Body, string Key)> ReturnCalls = new();
        public Func<SupplierDebtRequest, SupplierDebtResult>? DebtResult;
        public Func<int, Exception?> ReturnFailure = _ => null;
        public bool ApplyReturnBeforeFailure;
        public Action? BeforeSales;
        public int ReceiptsCalls;
        // 2026-12-06 (ревью денег): сделки-долги на «сервере» (их дописывает RecordDebtAsync, как настоящий сервер), очередь неотправленных продаж, неполный список приходов.
        public readonly Dictionary<string, List<SupplierDeal>> Deals = new(StringComparer.OrdinalIgnoreCase);
        public bool DealsUnreadable;
        public Dictionary<string, double>? Pending = new();
        public bool ReceiptsComplete = true;
        // 2026-12-06 (второе ревью): номера начислений в журнале записи долгов, исход снятия строки очереди, с какой даты читались продажи
        public readonly List<int> Queued = new();
        public DebtQueueCancel CancelResult = DebtQueueCancel.Removed;
        public readonly List<string> CancelCalls = new();
        public readonly List<DateTime> SinceCalls = new();

        public FakeGateway AddDeal(string supplierId, string marker, double amount)
        {
            if (!Deals.TryGetValue(supplierId, out var list))
                Deals[supplierId] = list = new List<SupplierDeal>();
            list.Add(new SupplierDeal("deal-" + marker, "Долги Альфа", "debt", amount, 0, amount, null, DateTime.Now, marker + " · приход", [], [], []));
            return this;
        }

        public FakeGateway Add(string id, DateTime at, params (string LineId, string Pid, double Qty, double Price)[] lines)
        {
            Receipts[id] = new SrvReceipt { Id = id, At = at, Lines = lines.Select(l => new SrvLine { Id = l.LineId, Pid = l.Pid, Qty = l.Qty, Price = l.Price }).ToList() };
            return this;
        }

        public FakeGateway Sell(string pid, DateTime at, double qty)
        {
            if (!Sales.TryGetValue(pid, out var list))
                Sales[pid] = list = new List<ConsignmentSaleEvent>();
            list.Add(new ConsignmentSaleEvent(at, qty));
            return this;
        }

        private static SupplierReceipt Build(SrvReceipt r) => new(r.Id, "sup1", "Альфа", "Кассир", r.At, r.Lines.Count, r.Lines.Sum(l => l.Qty * l.Price), 0,
            r.Lines.Select(l => new SupplierReceiptLine(l.Id, l.Pid, "Товар " + l.Pid, "", l.Qty, l.Price, l.Returned, "шт")).ToList(), Comment: r.Comment, NumberDisplay: "ПР-" + r.Id);

        public Task<ConsignmentReceipts> ReceiptsAsync(CancellationToken ct)
        {
            ReceiptsCalls++;
            return Task.FromResult(new ConsignmentReceipts(Receipts.Values.Select(Build).ToList(), ReceiptsComplete));
        }

        public Task<IReadOnlyList<SupplierDeal>> DealsAsync(string supplierId, CancellationToken ct)
        {
            if (DealsUnreadable)
                throw new HttpRequestException("deals down");
            return Task.FromResult<IReadOnlyList<SupplierDeal>>(Deals.TryGetValue(supplierId, out var l) ? l.ToList() : new List<SupplierDeal>());
        }

        public Task<IReadOnlyDictionary<string, double>?> PendingSalesAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, double>?>(Pending);

        public Task<SupplierReceipt?> ReceiptAsync(string id, CancellationToken ct) =>
            Task.FromResult(Receipts.TryGetValue(id, out var r) ? Build(r) : null);

        public Task<IReadOnlyList<ConsignmentSaleEvent>?> SaleEventsAsync(string productId, DateTime since, CancellationToken ct)
        {
            BeforeSales?.Invoke();
            SinceCalls.Add(since);
            if (SalesUnreadable.Contains(productId))
                return Task.FromResult<IReadOnlyList<ConsignmentSaleEvent>?>(null);
            var list = Sales.TryGetValue(productId, out var l) ? l.Where(e => e.At >= since).ToList() : new List<ConsignmentSaleEvent>();
            return Task.FromResult<IReadOnlyList<ConsignmentSaleEvent>?>(list);
        }

        public Task<SupplierReturnPosted> PostReturnAsync(string supplierId, IDictionary<string, object?> body, string idempotencyKey, CancellationToken ct)
        {
            ReturnCalls.Add((supplierId, body, idempotencyKey));
            var failure = ReturnFailure(ReturnCalls.Count);
            if (failure is null || ApplyReturnBeforeFailure)
            {
                var receipt = Receipts[(string)body["receipt_id"]!];
                foreach (var item in (IEnumerable<Dictionary<string, object?>>)body["items"]!)
                {
                    var line = receipt.Lines.First(l => l.Id == (string)item["receipt_item_id"]!);
                    line.Returned += double.Parse((string)item["qty"]!, System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            if (failure is not null)
                throw failure;
            return Task.FromResult(new SupplierReturnPosted("ret-" + ReturnCalls.Count, null));
        }

        public IReadOnlyList<int> QueuedChargeNumbers(string receiptId) => Queued;

        public Task<DebtQueueCancel> CancelQueuedChargeAsync(string marker, CancellationToken ct)
        {
            CancelCalls.Add(marker);
            return Task.FromResult(CancelResult);
        }

        public Task<SupplierDebtResult> RecordDebtAsync(SupplierDebtRequest request, CancellationToken ct)
        {
            DebtCalls.Add(request);
            var result = DebtResult?.Invoke(request) ?? new SupplierDebtResult(SupplierDebtResultKind.Created, "deal-" + DebtCalls.Count, request.Amount, null);
            if (result.Recorded && !Deals.GetValueOrDefault(request.SupplierId, new()).Any(d => d.Note.Contains(request.Marker)))
                AddDeal(request.SupplierId, request.Marker, request.Amount);
            return Task.FromResult(result);
        }
    }

    private static ConsignmentService Service(FakeGateway gw, Func<string?>? refusal = null) => new(gw, refusal ?? (() => null));

    // ------------------------------------------------------------------ журнал

    private static IDisposable Memory()
    {
        var old = PurchasesStore.ReadOnly;
        var oldDir = PurchasesStore.DataDirOverride;
        PurchasesStore.ReadOnly = true;
        PurchasesStore.DataDirOverride = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "consign-" + Guid.NewGuid().ToString("N")[..8]);
        PurchasesStore.Load().Consignments.Clear();
        return new Restore(() =>
        {
            PurchasesStore.ReadOnly = old;
            PurchasesStore.DataDirOverride = oldDir;
        });
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    private sealed class DiskJournal : IDisposable
    {
        private readonly bool _readOnly = PurchasesStore.ReadOnly;
        private readonly string? _dir = PurchasesStore.DataDirOverride;
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "consign-disk-" + Guid.NewGuid().ToString("N")[..8]);
        public string File => Path.Combine(Dir, "purchases.json");

        public DiskJournal()
        {
            PurchasesStore.ReadOnly = false;
            PurchasesStore.DataDirOverride = Dir;
            Directory.CreateDirectory(Dir);
        }

        public void Dispose()
        {
            PurchasesStore.ReadOnly = _readOnly;
            PurchasesStore.DataDirOverride = _dir;
            try
            {
                Directory.Delete(Dir, true);
            }
            catch
            {
                // чистка временной папки — не критично
            }
        }
    }

    private static FakeGateway One(double qty = 10, double price = 100) => new FakeGateway().Add("A", T0, ("la", "p1", qty, price));

    // ------------------------------------------------------------------ FIFO (чистый расчёт)

    [Fact]
    public void Fifo_SaleTakesEarliestLotFirst_AndOnlyLotsThatAlreadyArrived()
    {
        var lots = new[] { new ConsignmentLot("A", T0, 10), new ConsignmentLot("B", T0.AddDays(5), 10) };
        var result = ConsignmentFifo.Allocate(lots, [new ConsignmentSaleEvent(T0.AddDays(1), 4), new ConsignmentSaleEvent(T0.AddDays(6), 8)]);
        result["A"].Should().Be(10, "4 до прихода второй партии + 6 после, пока в первой было место");
        result["B"].Should().Be(2, "остаток 8-6 = 2 — из второй");
    }

    [Fact]
    public void Fifo_SaleBeforeAnyLot_IsNotConsignment()
    {
        var result = ConsignmentFifo.Allocate([new ConsignmentLot("A", T0, 10)], [new ConsignmentSaleEvent(T0.AddHours(-1), 5)]);
        result["A"].Should().Be(0, "своя партия, пришедшая раньше");
    }

    [Fact]
    public void Fifo_SaleAboveCapacity_StaysWithOwnGoods()
    {
        var result = ConsignmentFifo.Allocate([new ConsignmentLot("A", T0, 3)], [new ConsignmentSaleEvent(T0.AddDays(1), 10)]);
        result["A"].Should().Be(3, "больше, чем получено по консигнации, — свой товар");
    }

    [Fact]
    public void Fifo_CustomerReturn_GoesBackToLatestLotThatSold()
    {
        var lots = new[] { new ConsignmentLot("A", T0, 10), new ConsignmentLot("B", T0.AddDays(5), 10) };
        var result = ConsignmentFifo.Allocate(lots, [new ConsignmentSaleEvent(T0.AddDays(6), 12), new ConsignmentSaleEvent(T0.AddDays(7), -3)]);
        result["B"].Should().Be(0);
        result["A"].Should().Be(9, "возврат: сначала из второй (2), остальное — из первой");
    }

    // ------------------------------------------------------------------ расчёт

    [Fact]
    public void Calc_SoldToChargeAndUnsold_ByLine()
    {
        var doc = new ConsignmentDoc { Id = "A", Lines = [new ConsignmentLine { ProductId = "p1", Name = "Товар", Qty = 10, Price = 100, ReceiptLineId = "la" }] };
        var st = ConsignmentCalc.Build(doc, true, new Dictionary<string, double> { ["p1"] = 4 }, "", serverCharges: []);
        st.SoldQty.Should().Be(4);
        st.UnsoldQty.Should().Be(6);
        st.ToChargeQty.Should().Be(4);
        st.ToChargeAmount.Should().Be(400);
        st.CanCharge.Should().BeTrue();
        st.CanReturn.Should().BeTrue();
        st.Settled.Should().BeFalse();
    }

    [Fact]
    public void Calc_ChargedQuantity_IsNotChargedTwice_AndPendingChargeBlocksNewOne()
    {
        var doc = new ConsignmentDoc { Id = "A", Lines = [new ConsignmentLine { ProductId = "p1", Qty = 10, Price = 100 }] };
        doc.Charges.Add(new ConsignmentCharge { N = 1, Amount = 300, Done = false, Lines = [new ConsignmentQty { ProductId = "p1", Qty = 3 }] });
        var st = ConsignmentCalc.Build(doc, true, new Dictionary<string, double> { ["p1"] = 5 }, "");
        st.ToChargeQty.Should().Be(2, "3 уже заняты начислением (даже не законченным)");
        st.CanCharge.Should().BeFalse("пока есть не законченное начисление — новое не создаётся");
    }

    [Fact]
    public void Calc_ReturnedBySupplier_ReducesWhatCanBeSold()
    {
        var doc = new ConsignmentDoc { Id = "A", Lines = [new ConsignmentLine { ProductId = "p1", Qty = 10, Price = 100, Returned = 6 }] };
        var st = ConsignmentCalc.Build(doc, true, new Dictionary<string, double> { ["p1"] = 9 }, "");
        st.SoldQty.Should().Be(4, "продать можно не больше, чем осталось после возврата поставщику");
        st.UnsoldQty.Should().Be(0);
    }

    [Fact]
    public void Calc_LocalReturnNotYetOnServer_IsCountedFromJournal()
    {
        var doc = new ConsignmentDoc { Id = "A", Lines = [new ConsignmentLine { ProductId = "p1", Qty = 10, Price = 100 }] };
        doc.Returns.Add(new ConsignmentReturnOp { N = 1, Key = "k", Done = true, Lines = [new ConsignmentReturnLine { ProductId = "p1", Qty = 3 }] });
        ConsignmentCalc.Capacities(doc, "p1").Sum().Should().Be(7);
    }

    [Fact]
    public void Calc_SoldUnknown_ClosesMoneyButtons()
    {
        var doc = new ConsignmentDoc { Id = "A", Lines = [new ConsignmentLine { ProductId = "p1", Qty = 10, Price = 100 }] };
        var st = ConsignmentCalc.Build(doc, true, null, "нет продаж");
        st.SoldKnown.Should().BeFalse();
        st.CanCharge.Should().BeFalse();
        st.CanReturn.Should().BeFalse();
    }

    // ------------------------------------------------------------------ метка

    [Fact]
    public void Marker_InCommentAndDebtMarker()
    {
        ConsignmentRules.WithMarker("").Should().Be("[Консигнация]");
        ConsignmentRules.WithMarker("  привезли до пятницы ").Should().Be("[Консигнация] привезли до пятницы");
        ConsignmentRules.HasMarker("комментарий: [Консигнация] привезли").Should().BeTrue();
        ConsignmentRules.HasMarker("комментарий: обычный приход").Should().BeFalse();
        ConsignmentRules.DebtMarker("abc-123", 2).Should().Be("consign:abc-123-2");
    }

    [Fact]
    public void DebtMarker_IsKnownToDebtRecorder_AndExactOnly()
    {
        var deal = new SupplierDeal("d1", "Долги Альфа", "debt", 400, 0, 400, null, DateTime.Now, "consign:A-1 · приход 01.12.2026 10:00, срок 30 дн. · NurCRM", [], [], []);
        SupplierDebtRecorder.HasMarker(deal, "consign:A-1").Should().BeTrue();
        SupplierDebtRecorder.HasMarker(deal, "consign:A-10").Should().BeFalse("метка целиком, а не её начало");
        var other = new SupplierDeal("d2", "Долги Альфа", "debt", 400, 0, 400, null, DateTime.Now, "consign:A-10 · приход", [], [], []);
        SupplierDebtRecorder.HasMarker(other, "consign:A-1").Should().BeFalse();
    }

    [Fact]
    public void Register_IsIdempotent_DoesNotWipeCharges()
    {
        using var mem = Memory();
        var lines = new[] { new ConsignmentLine { ProductId = "p1", Name = "Товар", Qty = 5, Price = 10 } };
        ConsignmentService.Register("R1", "s1", "Альфа", T0, "ПР-1", lines).Should().BeNull();
        var doc = PurchasesStore.Consignments().Single();
        doc.Charges.Add(new ConsignmentCharge { N = 1, Marker = "consign:R1-1", Amount = 5, Done = true });
        PurchasesStore.TrySaveConsignment(doc, out _).Should().BeTrue();
        ConsignmentService.Register("R1", "s1", "Альфа", T0, "ПР-1", lines).Should().BeNull("повтор финишера не создаёт вторую запись");
        PurchasesStore.Consignments().Should().ContainSingle().Which.Charges.Should().HaveCount(1, "начисление не затёрто");
        ConsignmentService.Register("", "s1", "Альфа", T0, "", lines).Should().NotBeNull("без номера прихода запись не создаётся");
    }

    // ------------------------------------------------------------------ чтение

    [Fact]
    public async Task Load_FindsConsignmentOnServerByMarker_AndIgnoresOrdinaryReceipts()
    {
        using var mem = Memory();
        var gw = One();
        gw.Add("plain", T0, ("lp", "p2", 5, 50));
        gw.Receipts["plain"].Comment = "комментарий: обычный приход";
        var snap = await Service(gw).LoadAsync();
        snap.Items.Should().ContainSingle(i => i.Doc.Id == "A");
    }

    [Fact]
    public async Task Load_ComputesSoldBySales_AndShowsUnsold()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        var st = (await Service(gw).LoadAsync()).Items.Single();
        st.SoldKnown.Should().BeTrue();
        st.SoldQty.Should().Be(4);
        st.UnsoldQty.Should().Be(6);
        st.ToChargeAmount.Should().Be(400);
    }

    [Fact]
    public async Task Load_SalesNotReadable_MoneyActionsClosedWithReason()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.SalesUnreadable.Add("p1");
        var svc = Service(gw);
        var st = (await svc.LoadAsync()).Items.Single();
        st.SoldKnown.Should().BeFalse();
        st.SoldProblem.Should().NotBeEmpty();
        st.CanCharge.Should().BeFalse();
        var charge = await svc.ChargeAsync("A");
        charge.Warning.Should().BeTrue();
        (await svc.ReturnAsync("A")).Warning.Should().BeTrue();
        gw.DebtCalls.Should().BeEmpty();
        gw.ReturnCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Load_TwoReceipts_FifoSplitsSalesBetweenThem()
    {
        using var mem = Memory();
        var gw = new FakeGateway().Add("A", T0, ("la", "p1", 5, 100)).Add("B", T0.AddDays(2), ("lb", "p1", 5, 100)).Sell("p1", T0.AddDays(3), 7);
        var svc = Service(gw);
        var items = (await svc.LoadAsync()).Items;
        items.Single(i => i.Doc.Id == "A").ToChargeAmount.Should().Be(500);
        items.Single(i => i.Doc.Id == "B").ToChargeAmount.Should().Be(200);
        (await svc.ChargeAsync("A", 500)).Done.Should().BeTrue();
        var after = (await svc.LoadAsync()).Items;
        after.Single(i => i.Doc.Id == "A").ToChargeAmount.Should().Be(0);
        after.Single(i => i.Doc.Id == "B").ToChargeAmount.Should().Be(200, "проданное первого прихода не «переехало» на второй");
        gw.DebtCalls.Should().ContainSingle();
    }

    [Fact]
    public async Task Load_LocalDocNotOnServer_ActionsClosed()
    {
        using var mem = Memory();
        var gw = One();
        ConsignmentService.Register("Z", "sup1", "Альфа", T0, "ПР-Z", [new ConsignmentLine { ProductId = "p9", Name = "Нет такого", Qty = 3, Price = 10 }]).Should().BeNull();
        var svc = Service(gw);
        var z = (await svc.LoadAsync()).Items.Single(i => i.Doc.Id == "Z");
        z.OnServer.Should().BeFalse();
        z.CanCharge.Should().BeFalse();
        (await svc.ChargeAsync("Z")).Warning.Should().BeTrue();
        gw.DebtCalls.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ «Начислить долг за проданное»

    [Fact]
    public async Task Charge_RecordsDebtOnce_WithMarker_AndNextChargeIsOnlyForNewSales()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        var svc = Service(gw);
        var first = await svc.ChargeAsync("A", 400);
        first.Done.Should().BeTrue();
        first.Warning.Should().BeFalse();
        var call = gw.DebtCalls.Should().ContainSingle().Subject;
        call.Marker.Should().Be("consign:A-1");
        call.Amount.Should().Be(400);
        call.SupplierId.Should().Be("sup1");
        call.Source.Should().Be("consignment");

        var again = await svc.ChargeAsync("A");
        again.Done.Should().BeFalse();
        again.Warning.Should().BeFalse("начислять нечего — это не ошибка");
        gw.DebtCalls.Should().HaveCount(1, "второй долг за то же проданное не создаётся");

        gw.Sell("p1", T0.AddDays(2), 3);
        (await svc.ChargeAsync("A", 300)).Done.Should().BeTrue();
        gw.DebtCalls.Should().HaveCount(2);
        gw.DebtCalls[1].Marker.Should().Be("consign:A-2");
        gw.DebtCalls[1].Amount.Should().Be(300, "только новые продажи");
    }

    [Fact]
    public async Task Charge_DebtFailed_StaysPending_AndRetryUsesSameMarkerAmountAndTime()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.DebtResult = r => new SupplierDebtResult(SupplierDebtResultKind.Failed, null, r.Amount, "нет связи");
        var svc = Service(gw);
        var first = await svc.ChargeAsync("A", 400);
        first.Warning.Should().BeTrue();
        first.Done.Should().BeFalse();
        PurchasesStore.Consignments().Single().Charges.Should().ContainSingle(c => !c.Done && c.Marker == "consign:A-1" && c.Amount == 400);

        gw.Sell("p1", T0.AddDays(2), 2); // пока не получалось, продали ещё — повтор всё равно на прежнюю сумму
        gw.DebtResult = null;
        var retry = await svc.ChargeAsync("A", 400);
        retry.Done.Should().BeTrue();
        gw.DebtCalls.Should().HaveCount(2);
        gw.DebtCalls[1].Marker.Should().Be(gw.DebtCalls[0].Marker);
        gw.DebtCalls[1].Amount.Should().Be(gw.DebtCalls[0].Amount);
        gw.DebtCalls[1].ReceiptAt.Should().Be(gw.DebtCalls[0].ReceiptAt, "то же время начисления — сделку найдёт защита от двойной записи");
        (await svc.LoadAsync()).Items.Single().ToChargeAmount.Should().Be(200, "новые 2 штуки ждут следующего начисления");
    }

    [Fact]
    public async Task Charge_AmountChangedSinceConfirm_ChargesNothing()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 5);
        var result = await Service(gw).ChargeAsync("A", 400);
        result.Warning.Should().BeTrue();
        result.Done.Should().BeFalse();
        gw.DebtCalls.Should().BeEmpty();
        PurchasesStore.Consignments().SelectMany(c => c.Charges).Should().BeEmpty("до подтверждённой суммы запись начисления не создаётся");
    }

    [Fact]
    public async Task Charge_JournalCannotBeWritten_NoMoneyIsSent_ThenRetryWorks()
    {
        using var disk = new DiskJournal();
        PurchasesStore.TrySaveConsignment(new ConsignmentDoc { Id = "other", SupplierId = "s", SupplierName = "Иной", Number = "X" }, out _).Should().BeTrue();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        FileStream? held = null;
        gw.BeforeSales = () => held ??= new FileStream(disk.File, FileMode.Open, FileAccess.ReadWrite, FileShare.None); // журнал занят после чтения, до записи начисления
        var svc = Service(gw);
        try
        {
            var result = await svc.ChargeAsync("A", 400);
            result.NotSaved.Should().BeTrue();
            result.Warning.Should().BeTrue();
            gw.DebtCalls.Should().BeEmpty("начисление не записалось — долг не создаётся");
        }
        finally
        {
            held?.Dispose();
            gw.BeforeSales = null;
        }
        (await svc.ChargeAsync("A", 400)).Done.Should().BeTrue("файл освободился — начисление проходит");
        gw.DebtCalls.Should().ContainSingle();
    }

    [Fact]
    public async Task Charge_NoRights_NothingHappens()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        var svc = Service(gw, () => "Только владелец");
        var result = await svc.ChargeAsync("A", 400);
        result.Warning.Should().BeTrue();
        result.Text.Should().Be("Только владелец");
        (await svc.ReturnAsync("A", 6)).Text.Should().Be("Только владелец");
        gw.DebtCalls.Should().BeEmpty();
        gw.ReturnCalls.Should().BeEmpty();
        gw.ReceiptsCalls.Should().Be(0, "без прав сервер даже не читается");
    }

    // ------------------------------------------------------------------ «Вернуть непроданное»

    [Fact]
    public async Task Return_PostsUnsold_WithoutMoneyCompensation_AndOnlyOnce()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        var svc = Service(gw);
        var result = await svc.ReturnAsync("A", 6);
        result.Done.Should().BeTrue();
        result.Warning.Should().BeFalse();
        var call = gw.ReturnCalls.Should().ContainSingle().Subject;
        call.Supplier.Should().Be("sup1");
        call.Key.Should().NotBeNullOrEmpty();
        call.Body["compensation"].Should().Be("none");
        call.Body["reason"].Should().Be("other");
        call.Body["receipt_id"].Should().Be("A");
        ((string)call.Body["comment"]!).Should().Contain(ConsignmentRules.Marker);
        var item = ((IEnumerable<Dictionary<string, object?>>)call.Body["items"]!).Should().ContainSingle().Subject;
        item["product_id"].Should().Be("p1");
        item["qty"].Should().Be("6");
        item["receipt_item_id"].Should().Be("la");

        var st = (await svc.LoadAsync()).Items.Single();
        st.UnsoldQty.Should().Be(0);
        st.ReturnedQty.Should().Be(6);
        (await svc.ReturnAsync("A")).Done.Should().BeFalse();
        gw.ReturnCalls.Should().HaveCount(1, "второй возврат не оформляется");
    }

    [Fact]
    public async Task Return_ResponseLost_RetryUsesSameKey()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.ReturnFailure = n => n == 1 ? new HttpRequestException("reset") : null;
        var svc = Service(gw);
        var first = await svc.ReturnAsync("A", 6);
        first.Warning.Should().BeTrue();
        first.Done.Should().BeFalse();
        PurchasesStore.Consignments().Single().Returns.Should().ContainSingle(r => !r.Done && r.Key.Length > 0);

        var retry = await svc.ReturnAsync("A", 6);
        retry.Done.Should().BeTrue();
        gw.ReturnCalls.Should().HaveCount(2);
        gw.ReturnCalls[1].Key.Should().Be(gw.ReturnCalls[0].Key, "тот же ключ повтора — сервер не оформит второй возврат");
        gw.Receipts["A"].Lines[0].Returned.Should().Be(6);
    }

    [Fact]
    public async Task Return_ReachedServerButAnswerLost_RetryDoesNotSendAgain()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.ReturnFailure = n => n == 1 ? new HttpRequestException("reset") : null;
        gw.ApplyReturnBeforeFailure = true; // возврат дошёл и записан, ответ потерян
        var svc = Service(gw);
        (await svc.ReturnAsync("A", 6)).Done.Should().BeFalse();
        var retry = await svc.ReturnAsync("A", 6);
        retry.Done.Should().BeTrue();
        gw.ReturnCalls.Should().HaveCount(1, "«возвращено» на сервере уже выросло — второй раз не отправляем");
        gw.Receipts["A"].Lines[0].Returned.Should().Be(6, "не 12");
        PurchasesStore.Consignments().Single().Returns.Should().ContainSingle(r => r.Done);
    }

    [Fact]
    public async Task Return_ServerRefuses_RecordIsRemoved_NextAttemptGetsNewKey()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.ReturnFailure = n => n == 1 ? new ApiException("Количество больше остатка", 400) : null;
        var svc = Service(gw);
        var refused = await svc.ReturnAsync("A", 6);
        refused.Warning.Should().BeTrue();
        PurchasesStore.Consignments().Single().Returns.Should().BeEmpty("отказ сервера — возврата нет, «не завершённого» не остаётся");
        (await svc.ReturnAsync("A", 6)).Done.Should().BeTrue();
        gw.ReturnCalls[1].Key.Should().NotBe(gw.ReturnCalls[0].Key);
    }

    [Fact]
    public async Task Return_QuantityChangedSinceConfirm_ReturnsNothing()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        var svc = Service(gw);
        gw.Sell("p1", T0.AddDays(2), 1); // после подтверждения продали ещё одну
        var result = await svc.ReturnAsync("A", 6);
        result.Warning.Should().BeTrue();
        gw.ReturnCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Return_JournalCannotBeWritten_NothingIsSent()
    {
        using var disk = new DiskJournal();
        PurchasesStore.TrySaveConsignment(new ConsignmentDoc { Id = "other", SupplierId = "s", SupplierName = "Иной", Number = "X" }, out _).Should().BeTrue();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        FileStream? held = null;
        gw.BeforeSales = () => held ??= new FileStream(disk.File, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var result = await Service(gw).ReturnAsync("A", 6);
            result.NotSaved.Should().BeTrue();
            gw.ReturnCalls.Should().BeEmpty("запись операции не проверена — возврат не отправляется");
        }
        finally
        {
            held?.Dispose();
        }
    }

    // ================================================================== 2026-12-06: ревью денег волны 5

    // ---- п. 1: «уже начислено» и номер — по серверным сделкам, а не по журналу этого ПК

    [Fact]
    public async Task Review1_SecondPc_EmptyJournal_ServerChargeIsCounted()
    {
        using var mem = Memory(); // журнал этого ПК пуст: начисление сделала другая касса
        var gw = One().Sell("p1", T0.AddDays(1), 6).AddDeal("sup1", "consign:A-1", 400);
        var svc = Service(gw);
        var st = (await svc.LoadAsync()).Items.Single();
        st.ChargesKnown.Should().BeTrue();
        st.ChargedAmount.Should().Be(400);
        st.ToChargeAmount.Should().Be(200, "продано 6 × 100 − уже начислено на сервере 400");
        var result = await svc.ChargeAsync("A", 200);
        result.Done.Should().BeTrue();
        gw.DebtCalls.Should().ContainSingle().Which.Marker.Should().Be("consign:A-2", "номер — следующий по серверу, метка не повторяется");
        gw.DebtCalls[0].Amount.Should().Be(200);
    }

    [Fact]
    public async Task Review1_SecondPc_ServerChargeCoversAllSold_NothingToCharge()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4).AddDeal("sup1", "consign:A-1", 400);
        var svc = Service(gw);
        (await svc.LoadAsync()).Items.Single().ToChargeAmount.Should().Be(0);
        (await svc.ChargeAsync("A")).Done.Should().BeFalse();
        gw.DebtCalls.Should().BeEmpty("второй долг за то же проданное не создаётся");
    }

    [Fact]
    public async Task Review1_DealsNotReadable_ChargeClosedWithReason()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.DealsUnreadable = true;
        var svc = Service(gw);
        var st = (await svc.LoadAsync()).Items.Single();
        st.ChargesKnown.Should().BeFalse();
        st.ChargesProblem.Should().NotBeEmpty();
        st.CanCharge.Should().BeFalse();
        st.CanReturn.Should().BeFalse("без серверных начислений нельзя понять, что уже оплачено");
        var result = await svc.ChargeAsync("A", 400);
        result.Warning.Should().BeTrue();
        gw.DebtCalls.Should().BeEmpty();
    }

    [Fact]
    public void Review1_ServerCharges_ParsesWholeMarkerOnly()
    {
        var deals = new[]
        {
            new SupplierDeal("d1", "Долг", "debt", 400, 0, 400, null, null, "consign:A-1 · приход", [], [], []),
            new SupplierDeal("d2", "Долг", "debt", 90, 0, 90, null, null, "consign:A-10 · приход", [], [], []),
            new SupplierDeal("d3", "Долг", "debt", 70, 0, 70, null, null, "consign:AB-1 · приход", [], [], []),
            new SupplierDeal("d4", "Предоплата", "prepayment", 50, 0, 50, null, null, "consign:A-2", [], [], []),
        };
        var found = ConsignmentRules.ServerCharges(deals, "A");
        found.Select(c => c.N).Should().BeEquivalentTo(new[] { 1, 10 });
        found.Single(c => c.N == 1).Amount.Should().Be(400);
        ConsignmentRules.NextChargeNumber(new ConsignmentDoc { Id = "A" }, found).Should().Be(11);
    }

    [Fact]
    public void Review1_FindConflict_SameNumberDifferentAmount()
    {
        var doc = new ConsignmentDoc { Id = "A" };
        doc.Charges.Add(new ConsignmentCharge { N = 1, Marker = "consign:A-1", Amount = 300, Done = false });
        ConsignmentRules.FindConflict(doc, [new ConsignmentServerCharge(1, 300, "d")]).Should().BeNull("та же сумма — это наше же начисление");
        ConsignmentRules.FindConflict(doc, [new ConsignmentServerCharge(1, 400, "d")]).Should().NotBeNull("та же метка, другая сумма — чужое начисление");
        ConsignmentRules.FindConflict(doc, [new ConsignmentServerCharge(2, 400, "d")]).Should().BeNull();
    }

    [Fact]
    public async Task Review1_PendingChargeWithOtherAmountOnServer_ClosesCharging()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4).AddDeal("sup1", "consign:A-1", 150);
        ConsignmentService.Register("A", "sup1", "Альфа", T0, "ПР-A", [new ConsignmentLine { ProductId = "p1", Name = "Товар", Qty = 10, Price = 100, ReceiptLineId = "la" }]).Should().BeNull();
        var doc = PurchasesStore.Consignments().Single();
        doc.Charges.Add(new ConsignmentCharge { N = 1, Marker = "consign:A-1", Amount = 400, Done = false, Lines = [new ConsignmentQty { ProductId = "p1", Qty = 4 }] });
        PurchasesStore.TrySaveConsignment(doc, out _).Should().BeTrue();
        var svc = Service(gw);
        var st = (await svc.LoadAsync()).Items.Single();
        st.ChargesKnown.Should().BeFalse("сумма сделки на сервере (150) не равна ожидаемой (400)");
        (await svc.ChargeAsync("A")).Warning.Should().BeTrue();
        gw.DebtCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Review1_DebtRecorderConflict_RemovesLocalCharge_AndCreatesNothing()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.DebtResult = r => new SupplierDebtResult(SupplierDebtResultKind.Conflict, "d-x", r.Amount, "на сервере другая сумма");
        var result = await Service(gw).ChargeAsync("A", 400);
        result.Warning.Should().BeTrue();
        PurchasesStore.Consignments().Single().Charges.Should().BeEmpty("чужое начисление: наше убрано, «уже начислено» посчитается заново по серверу");
    }

    // ---- п. 2: покупатель вернул товар после начисления — возврат поставщику не отдаёт эти единицы

    [Fact]
    public async Task Review2_ChargedThenCustomerReturned_UnsoldIsZero_ReturnClosedWithReason()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 10).AddDeal("sup1", "consign:A-1", 1000).Sell("p1", T0.AddDays(2), -3);
        var svc = Service(gw);
        var st = (await svc.LoadAsync()).Items.Single();
        st.SoldQty.Should().Be(7);
        st.OverchargedQty.Should().Be(3);
        st.UnsoldQty.Should().Be(0, "3 штуки уже оплачены поставщику — вернуть их нельзя");
        st.CanReturn.Should().BeFalse();
        st.Settled.Should().BeFalse("переначисление надо поправить");
        var result = await svc.ReturnAsync("A");
        result.Warning.Should().BeTrue();
        result.Text.Should().Contain("вернул");
        gw.ReturnCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Review2_PartialOvercharge_ReturnLimitedToReallyUnsold()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 6).AddDeal("sup1", "consign:A-1", 600).Sell("p1", T0.AddDays(2), -2); // продано 4, начислено 6
        var st = (await Service(gw).LoadAsync()).Items.Single();
        st.OverchargedQty.Should().Be(2);
        st.UnsoldQty.Should().Be(4, "10 − продано 4 − переначислено 2");
        st.CanReturn.Should().BeTrue();
    }

    // ---- п. 3: возвраты покупателей уменьшают «продано» только в пределах консигнации

    [Fact]
    public void Review3_Fifo_CustomerReturnWithinOwnGoods_DoesNotReduceConsignmentSold()
    {
        var result = ConsignmentFifo.Allocate([new ConsignmentLot("A", T0, 10)], [new ConsignmentSaleEvent(T0.AddDays(1), 15), new ConsignmentSaleEvent(T0.AddDays(2), -2)]);
        result["A"].Should().Be(10, "из 15 проданных 5 — свой товар; возврат 2 уменьшает свой, а не консигнацию");
    }

    [Fact]
    public void Review3_Fifo_ReturnBeyondOwn_ReducesConsignment()
    {
        var result = ConsignmentFifo.Allocate([new ConsignmentLot("A", T0, 10)], [new ConsignmentSaleEvent(T0.AddDays(1), 12), new ConsignmentSaleEvent(T0.AddDays(2), -5)]);
        result["A"].Should().Be(7, "свои 2 вернулись первыми, остальные 3 — из консигнации");
    }

    // ---- п. 4: правка накладной и возврат поставщику по консигнации не создают и не списывают долг

    [Fact]
    public void Review4_PayKind_ConsignmentIsRecognised_ByNoteAndByMarker()
    {
        ReceiptEditPlanner.ParsePayKind("consignment").Should().Be(ReceiptPayKind.Consignment);
        ReceiptEditPlanner.PayKindOf("consignment", false, "debt", "").Should().Be(ReceiptPayKind.Consignment);
        ReceiptEditPlanner.PayKindOf(null, false, "debt", "[Консигнация] привезли").Should().Be(ReceiptPayKind.Consignment, "с другого ПК подписи журнала нет — узнаём по метке");
        ReceiptEditPlanner.PayKindOf("cash", false, "cash", "").Should().Be(ReceiptPayKind.Cash);
        ReceiptEditPlanner.PayKindOf(null, true, "", "").Should().Be(ReceiptPayKind.Debt);
        ReceiptEditPlanner.PayKindOf(null, false, "debt", "обычный").Should().Be(ReceiptPayKind.Debt);
    }

    [Fact]
    public void Review4_Consignment_NoAddendum_NoDebtOffset()
    {
        ReceiptEditPlanner.CanAddendum(ReceiptPayKind.Consignment).Should().BeFalse();
        ReceiptEditPlanner.DefaultCompensation(ReceiptPayKind.Consignment).Should().Be("none");
        var input = new EditLineInput("l1", "p1", "Товар", "шт", 5, 0, 10, 100, []);
        var plan = ReceiptEditPlanner.Build([input], new Dictionary<string, double> { ["l1"] = 8 }, ReceiptPayKind.Consignment);
        plan.IsValid.Should().BeFalse("увеличение количества по консигнации создало бы долг, которого нет");
        plan.Addenda.Should().BeEmpty();
        plan.Errors.Should().Contain(e => e.Contains("реализации"));
    }

    [Fact]
    public void Review4_KeepMarker_CommentEditCannotEraseIt()
    {
        ConsignmentRules.KeepMarker("[Консигнация] привезли", "привезли в пятницу").Should().Be("[Консигнация] привезли в пятницу");
        ConsignmentRules.KeepMarker("[Консигнация] привезли", "").Should().Be("[Консигнация]");
        ConsignmentRules.KeepMarker("[Консигнация] привезли", "[Консигнация] другое").Should().Be("[Консигнация] другое");
        ConsignmentRules.KeepMarker("обычный", "новый").Should().Be("новый");
        ConsignmentRules.KeepMarker("[Консигнация] x", null).Should().BeNull("комментарий не менялся");
    }

    [Fact]
    public void Review4_EditTouchesMoney_OnlyAmountOrPayment()
    {
        ConsignmentRules.EditTouchesMoney(1000, 1000, null, null).Should().BeFalse("цена продажи, номер накладной, комментарий");
        ConsignmentRules.EditTouchesMoney(1000, 1200, null, null).Should().BeTrue();
        ConsignmentRules.EditTouchesMoney(1000, 1000, "debt", null).Should().BeTrue("смена способа оплаты");
        ConsignmentRules.EditTouchesMoney(1000, 1000, null, 500).Should().BeTrue();
    }

    // ---- п. 5: журнал — межпроцессный замок, слияние по Id, битый файл не затирается

    private static ConsignmentDoc NewDoc() => new() { Id = "A", SupplierId = "s", SupplierName = "Альфа", Number = "ПР-A", Lines = [new ConsignmentLine { ProductId = "p1", Qty = 10, Price = 100 }] };

    [Fact]
    public void Review5_TwoSnapshots_SaveMerges_NotReplaces()
    {
        using var disk = new DiskJournal();
        PurchasesStore.TrySaveConsignment(NewDoc(), out _).Should().BeTrue();
        var pc1 = PurchasesStore.Consignments().Single();
        var pc2 = PurchasesStore.Consignments().Single();
        // два «снимка» одного документа (две программы) — каждый дописывает своё
        pc1.Charges.Add(new ConsignmentCharge { N = 1, Marker = "consign:A-1", Amount = 100, Done = true });
        PurchasesStore.TrySaveConsignment(pc1, out _).Should().BeTrue();
        var stale = new ConsignmentDoc { Id = "A", SupplierId = "s", SupplierName = "Альфа", Number = "ПР-A", Lines = pc2.Lines };
        stale.Returns.Add(new ConsignmentReturnOp { N = 1, Key = "k1", Lines = [new ConsignmentReturnLine { ProductId = "p1", Qty = 2 }] });
        PurchasesStore.TrySaveConsignment(stale, out _).Should().BeTrue();
        var merged = PurchasesStore.Consignments().Single();
        merged.Charges.Should().ContainSingle(c => c.N == 1 && c.Done, "чужое начисление не потеряно");
        merged.Returns.Should().ContainSingle(r => r.Key == "k1");
    }

    [Fact]
    public void Review5_NumberCollisionWithOtherAmount_IsRefused_JournalUntouched()
    {
        using var disk = new DiskJournal();
        var doc = NewDoc();
        doc.Charges.Add(new ConsignmentCharge { N = 1, Marker = "consign:A-1", Amount = 100, Done = true });
        PurchasesStore.TrySaveConsignment(doc, out _).Should().BeTrue();
        var other = NewDoc();
        other.Charges.Add(new ConsignmentCharge { N = 1, Marker = "consign:A-1", Amount = 250, Done = false });
        PurchasesStore.TrySaveConsignment(other, out var error).Should().BeFalse();
        error.Should().NotBeEmpty();
        PurchasesStore.Consignments().Single().Charges.Should().ContainSingle().Which.Amount.Should().Be(100);
    }

    [Fact]
    public void Review5_DroppedOperation_IsNotResurrectedByMerge()
    {
        using var disk = new DiskJournal();
        var doc = NewDoc();
        doc.Returns.Add(new ConsignmentReturnOp { N = 1, Key = "k1", Lines = [new ConsignmentReturnLine { ProductId = "p1", Qty = 2 }] });
        PurchasesStore.TrySaveConsignment(doc, out _).Should().BeTrue();
        var fresh = PurchasesStore.Consignments().Single();
        fresh.Returns.Clear(); // сервер отказал — операция убрана намеренно
        PurchasesStore.TrySaveConsignment(fresh, out _, dropReturnKey: "k1").Should().BeTrue();
        PurchasesStore.Consignments().Single().Returns.Should().BeEmpty();
    }

    [Fact]
    public void Review5_GateBusy_SaveIsRefused_NotDoneWithoutLock()
    {
        using var disk = new DiskJournal();
        PurchasesStore.TrySaveConsignment(NewDoc(), out _).Should().BeTrue();
        var oldWait = PurchasesStore.GateWait;
        PurchasesStore.GateWait = TimeSpan.FromMilliseconds(150);
        try
        {
            using (PurchasesStore.HoldGateForTests())
            {
                var doc = NewDoc();
                doc.Charges.Add(new ConsignmentCharge { N = 1, Marker = "consign:A-1", Amount = 100 });
                PurchasesStore.TrySaveConsignment(doc, out var error).Should().BeFalse("замок журнала занят другой программой");
                error.Should().Contain("занят");
            }
            PurchasesStore.Consignments().Single().Charges.Should().BeEmpty();
            var again = NewDoc();
            again.Charges.Add(new ConsignmentCharge { N = 1, Marker = "consign:A-1", Amount = 100 });
            PurchasesStore.TrySaveConsignment(again, out _).Should().BeTrue("замок освободился");
        }
        finally
        {
            PurchasesStore.GateWait = oldWait;
        }
    }

    [Fact]
    public void Review5_CorruptJournal_SaveRefuses_FileIsNotOverwritten()
    {
        using var disk = new DiskJournal();
        File.WriteAllText(disk.File, "{ это не json");
        PurchasesStore.TrySaveConsignment(NewDoc(), out var error).Should().BeFalse();
        error.Should().NotBeEmpty();
        File.ReadAllText(disk.File).Should().Be("{ это не json", "битый файл не затирается пустым снимком");
    }

    [Fact]
    public void Review5_CorruptJournal_OrdinaryRead_RestoresFromBackup()
    {
        using var disk = new DiskJournal();
        var doc = NewDoc();
        doc.Charges.Add(new ConsignmentCharge { N = 1, Marker = "consign:A-1", Amount = 100, Done = true });
        PurchasesStore.TrySaveConsignment(doc, out _).Should().BeTrue();
        var again = PurchasesStore.Consignments().Single();
        again.Charges.Add(new ConsignmentCharge { N = 2, Marker = "consign:A-2", Amount = 50, Done = true });
        PurchasesStore.TrySaveConsignment(again, out _).Should().BeTrue(); // теперь есть .bak
        File.Exists(disk.File + ".bak").Should().BeTrue();
        File.WriteAllText(disk.File, "{ порча");
        PurchasesStore.Consignments().Should().ContainSingle("данные восстановлены из копии, а не начаты с нуля")
            .Which.Charges.Should().NotBeEmpty();
    }

    // ---- п. 6: «продано» не знает неотправленных продаж этой кассы

    [Fact]
    public async Task Review6_QueuedSales_BlockReturn_NotCharge()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.Pending = new Dictionary<string, double> { ["p1"] = 2 };
        var svc = Service(gw);
        var st = (await svc.LoadAsync()).Items.Single();
        st.PendingSalesProblem.Should().NotBeEmpty();
        st.CanReturn.Should().BeFalse("«продано» может быть занижено — непроданное завышено");
        st.CanCharge.Should().BeTrue("начисление по уже известному проданному ничем не рискует");
        var result = await svc.ReturnAsync("A");
        result.Warning.Should().BeTrue();
        gw.ReturnCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Review6_QueueNotReadable_BlocksReturn()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.Pending = null;
        var st = (await Service(gw).LoadAsync()).Items.Single();
        st.PendingSalesProblem.Should().NotBeEmpty();
        st.CanReturn.Should().BeFalse();
    }

    [Fact]
    public async Task Review6_QueueOfOtherProduct_DoesNotBlock()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.Pending = new Dictionary<string, double> { ["other"] = 5 };
        (await Service(gw).LoadAsync()).Items.Single().CanReturn.Should().BeTrue();
    }

    // ---- п. 7: «Записать долг» на всю сумму — только когда приход точно обычный

    [Fact]
    public void Review7_Classify_OrdinaryConsignmentUnknown()
    {
        var at = T0;
        SupplierReceipt R(string id, string comment, DateTime when) => new(id, "s", "Альфа", "", when, 1, 100, 0, [], Comment: comment);
        var journal = new List<ConsignmentDoc> { new() { Id = "J", ReceivedAt = T0.AddDays(-30) } };
        ConsignmentRules.Classify(at, [R("o", "обычный", at.AddSeconds(1))], journal, 200).Should().Be(ConsignmentRules.PurchaseCheck.Ordinary);
        ConsignmentRules.Classify(at, [R("c", "[Консигнация] x", at)], journal, 200).Should().Be(ConsignmentRules.PurchaseCheck.Consignment);
        ConsignmentRules.Classify(at, [R("J", "", at)], journal, 200).Should().Be(ConsignmentRules.PurchaseCheck.Consignment, "в журнале этого ПК — консигнация, даже без метки");
        ConsignmentRules.Classify(T0.AddDays(-30), [], journal, 200).Should().Be(ConsignmentRules.PurchaseCheck.Consignment, "приход не нашёлся, но время закупки есть в журнале");
        // приходов загружено ровно лимит, закупка старше самого раннего загруженного — это «не определили», а не «обычный»
        var many = Enumerable.Range(0, 200).Select(i => R("r" + i, "обычный", T0.AddDays(i + 1))).ToList();
        ConsignmentRules.Classify(T0.AddDays(-5), many, [], 200).Should().Be(ConsignmentRules.PurchaseCheck.Unknown);
        ConsignmentRules.Classify(T0.AddDays(-5), many.Take(50).ToList(), [], 200).Should().Be(ConsignmentRules.PurchaseCheck.Ordinary, "список не обрезан — значит, прихода нет вовсе");
    }

    // ---- п. 8: список приходов прочитан не весь — деньги закрыты с причиной

    [Fact]
    public async Task Review8_ReceiptsIncomplete_MoneyClosedWithReason()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.ReceiptsComplete = false;
        var svc = Service(gw);
        var st = (await svc.LoadAsync()).Items.Single();
        st.CanCharge.Should().BeFalse();
        st.CanReturn.Should().BeFalse();
        st.SoldProblem.Should().Contain("Прочитаны не все приходы");
        (await svc.ChargeAsync("A", 400)).Warning.Should().BeTrue();
        gw.DebtCalls.Should().BeEmpty();
    }

    // ================================================================== 2026-12-06: второе ревью волны 5

    private static void SeedDoc(string id = "A", double qty = 10, params ConsignmentCharge[] charges)
    {
        ConsignmentService.Register(id, "sup1", "Альфа", T0, "ПР-" + id, [new ConsignmentLine { ProductId = "p1", Name = "Товар", Qty = qty, Price = 100, ReceiptLineId = "la" }]).Should().BeNull();
        if (charges.Length == 0)
            return;
        var doc = PurchasesStore.Consignments().Single(c => c.Id == id);
        doc.Charges.AddRange(charges);
        PurchasesStore.TrySaveConsignment(doc, out _).Should().BeTrue();
    }

    private static ConsignmentCharge Pending(int n, double amount, double qty) =>
        new() { N = n, Marker = "consign:A-" + n, Amount = amount, At = T0.AddDays(2), Done = false, Lines = [new ConsignmentQty { ProductId = "p1", Qty = qty }] };

    // ---- п. 1: законченное начисление не блокирует; не законченное — «Сверить с сервером»

    [Fact]
    public async Task Review2_1_DoneChargeEditedOnSite_DoesNotBlockCharging()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 6);
        var svc = Service(gw);
        (await svc.ChargeAsync("A", 600)).Done.Should().BeTrue();
        gw.Deals["sup1"][0] = gw.Deals["sup1"][0] with { Amount = 500, Remaining = 500 }; // владелец поправил сумму сделки на сайте (600 → 500)
        var st = (await svc.LoadAsync()).Items.Single();
        st.ChargesKnown.Should().BeTrue("законченное начисление блокировать навсегда нельзя — «уже начислено» берётся с сервера");
        st.ChargesConflict.Should().BeFalse();
        st.ChargedAmount.Should().Be(500);
        st.ToChargeAmount.Should().Be(100);
        (await svc.ChargeAsync("A", 100)).Done.Should().BeTrue();
    }

    [Fact]
    public async Task Review2_1_PendingConflict_ReconcileAcceptsServerAmount_AndUnblocks()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4).AddDeal("sup1", "consign:A-1", 150);
        SeedDoc("A", 10, Pending(1, 400, 4));
        var svc = Service(gw);
        var st = (await svc.LoadAsync()).Items.Single();
        st.ChargesKnown.Should().BeFalse();
        st.ChargesConflict.Should().BeTrue("метка есть на сервере на другую сумму");
        st.ChargesProblem.Should().Contain("Сверить с сервером");
        var result = await svc.ReconcileAsync("A");
        result.Done.Should().BeTrue();
        result.Warning.Should().BeFalse();
        var charge = PurchasesStore.Consignments().Single().Charges.Single();
        charge.Done.Should().BeTrue();
        charge.Amount.Should().Be(150, "принята сумма сервера");
        gw.CancelCalls.Should().Equal("consign:A-1");
        gw.DebtCalls.Should().BeEmpty("сверка денег не создаёт");
        var after = (await svc.LoadAsync()).Items.Single();
        after.ChargesKnown.Should().BeTrue();
        after.ToChargeAmount.Should().Be(250, "продано 4 × 100 − принятые 150");
    }

    [Fact]
    public async Task Review2_1_Reconcile_RefusedForCashier_AndNothingToReconcile()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4).AddDeal("sup1", "consign:A-1", 150);
        SeedDoc("A", 10, Pending(1, 400, 4));
        (await Service(gw, () => "нет прав").ReconcileAsync("A")).Warning.Should().BeTrue();
        PurchasesStore.Consignments().Single().Charges.Single().Amount.Should().Be(400, "кассир журнал не меняет");
        var other = One().Sell("p1", T0.AddDays(1), 4);
        (await Service(other).ReconcileAsync("A")).Done.Should().BeFalse("на сервере такой метки нет — сверять нечего");
        PurchasesStore.Consignments().Single().Charges.Single().Amount.Should().Be(400);
    }

    // ---- п. 2: отмена незаконченного начисления с проверкой записи

    [Fact]
    public async Task Review2_2_PendingLargerThanToCharge_CancelThenChargeRecalculates()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4).Sell("p1", T0.AddDays(2), -2); // продано 2, а начисление не законченное на 4
        SeedDoc("A", 10, Pending(1, 400, 4));
        var svc = Service(gw);
        var blocked = await svc.ChargeAsync("A");
        blocked.Warning.Should().BeTrue();
        blocked.Text.Should().Contain("Отменить начисление");
        gw.DebtCalls.Should().BeEmpty();
        var cancel = await svc.CancelChargeAsync("A");
        cancel.Done.Should().BeTrue();
        PurchasesStore.Consignments().Single().Charges.Should().BeEmpty();
        gw.CancelCalls.Should().Equal("consign:A-1");
        (await svc.ChargeAsync("A", 200)).Done.Should().BeTrue();
        gw.DebtCalls.Should().ContainSingle().Which.Amount.Should().Be(200, "пересчитано по свежим данным");
    }

    [Fact]
    public async Task Review2_2_Cancel_DealAlreadyOnServer_OrDealsUnreadable_OrInFlight_IsRefused()
    {
        using var mem = Memory();
        var onServer = One().Sell("p1", T0.AddDays(1), 4).AddDeal("sup1", "consign:A-1", 400);
        SeedDoc("A", 10, Pending(1, 400, 4));
        (await Service(onServer).CancelChargeAsync("A")).Warning.Should().BeTrue("сделка с этой меткой уже есть — отменять нельзя");
        var unreadable = One().Sell("p1", T0.AddDays(1), 4);
        unreadable.DealsUnreadable = true;
        (await Service(unreadable).CancelChargeAsync("A")).Warning.Should().BeTrue("сервер не прочитан — сделка могла создаться");
        var inFlight = One().Sell("p1", T0.AddDays(1), 4);
        inFlight.CancelResult = DebtQueueCancel.MaybeInFlight;
        (await Service(inFlight).CancelChargeAsync("A")).Warning.Should().BeTrue("запрос на создание ушёл только что");
        var done = One().Sell("p1", T0.AddDays(1), 4);
        done.CancelResult = DebtQueueCancel.AlreadyDone;
        (await Service(done).CancelChargeAsync("A")).Warning.Should().BeTrue();
        PurchasesStore.Consignments().Single().Charges.Should().ContainSingle("ни одна отмена не тронула журнал");
    }

    [Fact]
    public async Task Review2_2_Cancel_JournalNotSaved_IsReportedAndChargeStays()
    {
        using var disk = new DiskJournal();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        SeedDoc("A", 10, Pending(1, 400, 4));
        var oldWait = PurchasesStore.GateWait;
        PurchasesStore.GateWait = TimeSpan.FromMilliseconds(150);
        try
        {
            ConsignmentOutcome result;
            using (PurchasesStore.HoldGateForTests())
                result = await Service(gw).CancelChargeAsync("A");
            result.NotSaved.Should().BeTrue("запись в журнал проверяется: замок занят — отмены нет");
            PurchasesStore.Consignments().Single().Charges.Should().ContainSingle();
        }
        finally
        {
            PurchasesStore.GateWait = oldWait;
        }
    }

    [Fact]
    public async Task Review2_2_ConflictBranch_RemovesChargeWithCheckedSave()
    {
        using var disk = new DiskJournal();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.DebtResult = r => new SupplierDebtResult(SupplierDebtResultKind.Conflict, "d-x", r.Amount, "на сервере другая сумма");
        var oldWait = PurchasesStore.GateWait;
        PurchasesStore.GateWait = TimeSpan.FromMilliseconds(150);
        try
        {
            SeedDoc("A");
            (await Service(gw).ChargeAsync("A", 400)).Warning.Should().BeTrue();
            PurchasesStore.Consignments().Single().Charges.Should().BeEmpty("конфликт убрал наше начисление, и запись проверена");
        }
        finally
        {
            PurchasesStore.GateWait = oldWait;
        }
    }

    // ---- п. 3: повтор строки очереди идёт через те же проверки

    private static SupplierDebtRequest Queued(string marker, double amount) =>
        new("sup1", "Альфа", marker, "", amount, T0, T0.AddDays(30), 30, "consignment");

    [Fact]
    public async Task Review2_3_RetryQueued_SameChecksAsCharge()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        SeedDoc("A", 10, Pending(1, 400, 4));
        var ok = await Service(gw).RetryQueuedAsync(Queued("consign:A-1", 400));
        ok.Recorded.Should().BeTrue();
        gw.DebtCalls.Should().ContainSingle().Which.Marker.Should().Be("consign:A-1");
        PurchasesStore.Consignments().Single().Charges.Single().Done.Should().BeTrue("журнал отмечен тем же путём, что у «Начислить»");
    }

    [Fact]
    public async Task Review2_3_RetryQueued_ChargeLargerThanToCharge_IsRefused()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4).Sell("p1", T0.AddDays(2), -2);
        SeedDoc("A", 10, Pending(1, 400, 4));
        var r = await Service(gw).RetryQueuedAsync(Queued("consign:A-1", 400));
        r.Recorded.Should().BeFalse();
        gw.DebtCalls.Should().BeEmpty("повтор не создаёт сделку мимо проверок консигнации");
    }

    [Fact]
    public async Task Review2_3_RetryQueued_NoJournalCharge_DropsRowAndNeverCreatesDeal()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        SeedDoc("A"); // purchases.json потерян: начисления в журнале нет, а строка очереди осталась
        var r = await Service(gw).RetryQueuedAsync(Queued("consign:A-1", 400));
        r.Recorded.Should().BeFalse();
        gw.DebtCalls.Should().BeEmpty();
        gw.CancelCalls.Should().ContainSingle().Which.Should().Be("consign:A-1", "сирота-строка снята");
        var withDeal = One().Sell("p1", T0.AddDays(1), 4).AddDeal("sup1", "consign:A-1", 400);
        var found = await Service(withDeal).RetryQueuedAsync(Queued("consign:A-1", 400));
        found.Kind.Should().Be(SupplierDebtResultKind.AlreadyRecorded, "сделка уже на сервере — второй долг не создаётся");
        withDeal.DebtCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Review2_3_RetryQueued_CashierIsRefused()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        SeedDoc("A", 10, Pending(1, 400, 4));
        (await Service(gw, () => "нет прав").RetryQueuedAsync(Queued("consign:A-1", 400))).Recorded.Should().BeFalse();
        gw.DebtCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Review2_3_RecorderRecordAsync_ConsignmentSource_IsRoutedAndRefusedWithoutRights()
    {
        var old = SupplierDebtRecorder.ConsignmentRefusal;
        try
        {
            SupplierDebtRecorder.ConsignmentRefusal = null; // приложение не задало права — повтор закрыт
            var r = await SupplierDebtRecorder.RecordAsync(null!, Queued("consign:A-1", 400));
            r.Kind.Should().Be(SupplierDebtResultKind.Failed);
            SupplierDebtRecorder.ConsignmentRefusal = () => "нет прав";
            (await SupplierDebtRecorder.RecordAsync(null!, Queued("consign:A-1", 400))).Error.Should().Contain("нет прав");
        }
        finally
        {
            SupplierDebtRecorder.ConsignmentRefusal = old;
        }
    }

    // ---- п. 4: номер учитывает журнал записи долгов

    [Fact]
    public async Task Review2_4_NextNumber_CountsDebtQueue_WhenJournalIsLost()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.Queued.AddRange([1, 2]);
        (await Service(gw).ChargeAsync("A", 400)).Done.Should().BeTrue();
        gw.DebtCalls.Should().ContainSingle().Which.Marker.Should().Be("consign:A-3", "номера 1 и 2 уже есть в журнале долгов — не повторяются");
        ConsignmentRules.NextChargeNumber(new ConsignmentDoc { Id = "A" }, null, [5]).Should().Be(6);
    }

    // ---- п. 5: приходы, удалённые на сайте, не участвуют в FIFO

    [Fact]
    public async Task Review2_5_ReceiptDeletedOnSite_IsNotGivenSales()
    {
        using var mem = Memory();
        var gw = One(10).Add("B", T0.AddDays(5), ("lb", "p1", 10, 100));
        gw.Sell("p1", T0.AddDays(1), 6).Sell("p1", T0.AddDays(6), 5);
        ConsignmentService.Register("A", "sup1", "Альфа", T0, "ПР-A", [new ConsignmentLine { ProductId = "p1", Name = "Товар", Qty = 10, Price = 100, ReceiptLineId = "la" }]).Should().BeNull();
        ConsignmentService.Register("DEL", "sup1", "Альфа", T0.AddDays(2), "ПР-DEL", [new ConsignmentLine { ProductId = "p1", Name = "Товар", Qty = 10, Price = 100, ReceiptLineId = "ld" }]).Should().BeNull();
        var items = (await Service(gw).LoadAsync()).Items;
        items.Single(i => i.Doc.Id == "A").SoldQty.Should().Be(10, "6 до удалённого прихода + 4 после, пока в А было место");
        items.Single(i => i.Doc.Id == "B").SoldQty.Should().Be(1, "поздний приход получает остаток 11 − 10 — удалённый приход продаж не забрал");
        items.Single(i => i.Doc.Id == "DEL").OnServer.Should().BeFalse();
        items.Single(i => i.Doc.Id == "DEL").SoldQty.Should().Be(0);
    }

    // ---- п. 6: дубль сделки после создания — предупреждение (см. ConsignmentRecorderReview2Tests), здесь — текст в исходе

    [Fact]
    public async Task Review2_6_DuplicateDeal_IsAWarning_ButChargeIsDone()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.DebtResult = r => new SupplierDebtResult(SupplierDebtResultKind.Duplicate, "d1", r.Amount, "ВНИМАНИЕ: на сервере 2 долга с меткой");
        var result = await Service(gw).ChargeAsync("A", 400);
        result.Done.Should().BeTrue();
        result.Warning.Should().BeTrue("владелец должен увидеть предупреждение");
        result.Text.Should().Contain("ВНИМАНИЕ");
        PurchasesStore.Consignments().Single().Charges.Single().Done.Should().BeTrue();
    }

    // ---- п. 7: общий «Возврат поставщику» ограничен непроданным

    [Fact]
    public async Task Review2_7_ReturnLimit_IsUnsoldOnly_PerReceiptLine()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        SeedDoc("A");
        var limit = await Service(gw).ReturnLimitAsync("A");
        limit.Known.Should().BeTrue();
        limit.UnsoldByLine["la"].Should().Be(6, "10 получено − 4 продано");
    }

    [Fact]
    public async Task Review2_7_ReturnLimit_Unknown_WhenSalesQueueOrDealsOrReceiptMissing()
    {
        using var mem = Memory();
        var queued = One().Sell("p1", T0.AddDays(1), 4);
        queued.Pending = new Dictionary<string, double> { ["p1"] = 1 };
        SeedDoc("A");
        (await Service(queued).ReturnLimitAsync("A")).Known.Should().BeFalse("есть неотправленные продажи — «продано» могло быть занижено");
        var noDeals = One().Sell("p1", T0.AddDays(1), 4);
        noDeals.DealsUnreadable = true;
        (await Service(noDeals).ReturnLimitAsync("A")).Known.Should().BeFalse();
        (await Service(One()).ReturnLimitAsync("нет-такого")).Known.Should().BeFalse();
    }

    [Fact]
    public async Task Review2_7_ReturnLimit_ChargedThenCustomerReturned_ExcludesPaidUnits()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 6).AddDeal("sup1", "consign:A-1", 600).Sell("p1", T0.AddDays(2), -2);
        SeedDoc("A");
        var limit = await Service(gw).ReturnLimitAsync("A");
        limit.Known.Should().BeTrue();
        limit.UnsoldByLine["la"].Should().Be(4, "10 − продано 4 − переначислено 2");
        limit.Problem.Should().NotBeEmpty();
    }

    // ---- п. 8: продажа до прихода + возврат покупателем после — «продано» не занижается

    [Fact]
    public void Review2_8_Fifo_SaleBeforeReceipt_ThenCustomerReturn_DoesNotReduceConsignmentSold()
    {
        var lots = new[] { new ConsignmentLot("A", T0, 10) };
        var withHistory = ConsignmentFifo.Allocate(lots, [new ConsignmentSaleEvent(T0.AddDays(-3), 1), new ConsignmentSaleEvent(T0.AddDays(1), 3), new ConsignmentSaleEvent(T0.AddDays(2), -1)]);
        withHistory["A"].Should().Be(3, "возврат относится к продаже до прихода (свой товар) — консигнация не меняется");
        var blind = ConsignmentFifo.Allocate(lots, [new ConsignmentSaleEvent(T0.AddDays(1), 3), new ConsignmentSaleEvent(T0.AddDays(2), -1)]);
        blind["A"].Should().Be(2, "без продажи до прихода возврат ошибочно списан бы с консигнации — потому события читаются раньше");
    }

    [Fact]
    public async Task Review2_8_Service_ReadsSalesBeforeReceiptDate()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(-3), 1).Sell("p1", T0.AddDays(1), 3).Sell("p1", T0.AddDays(2), -1);
        var st = (await Service(gw).LoadAsync()).Items.Single();
        gw.SinceCalls.Should().OnlyContain(s => s <= T0.AddDays(-ConsignmentService.OwnLookbackDays + 1), "продажи читаются за период до прихода");
        st.SoldQty.Should().Be(3);
        st.UnsoldQty.Should().Be(7);
    }

    // ================================================================== 2026-12-07: аудит 07.12 (дыры №2, №3, №4)

    // ---- дыра №2: повтор незаконченного возврата сверяется с текущим «непроданным»

    private static async Task<(FakeGateway Gw, ConsignmentService Svc)> HangingReturnAsync()
    {
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.ReturnFailure = n => n == 1 ? new HttpRequestException("reset") : null; // возврат 6 не дошёл до сервера, ответа нет
        var svc = Service(gw);
        (await svc.ReturnAsync("A", 6)).Done.Should().BeFalse();
        gw.Sell("p1", T0.AddDays(2), 2); // после обрыва продали ещё 2 — непроданного стало 4
        return (gw, svc);
    }

    [Fact]
    public async Task Review7_2_HangingReturn_SalesGrewAfterwards_YoungRecordIsNotResentBlindly()
    {
        using var mem = Memory();
        var (gw, svc) = await HangingReturnAsync();

        var retry = await svc.ReturnAsync("A");

        retry.Done.Should().BeFalse();
        retry.Warning.Should().BeTrue("прошлая отправка была только что и могла дойти — ждём, не шлём старые 6");
        gw.ReturnCalls.Should().HaveCount(1, "старое количество 6 при непроданном 4 увело бы остаток в минус — второй запрос не уходит");
    }

    [Fact]
    public async Task Review7_2_HangingReturn_SalesGrewAfterwards_OldRecordIsRecalculated_AndNewKeyUsed()
    {
        using var mem = Memory();
        var (gw, svc) = await HangingReturnAsync();
        var doc = PurchasesStore.Consignments().Single();
        doc.Returns.Single().At = DateTime.Now.AddMinutes(-10); // прошлая попытка давно — на сервер не дошла
        PurchasesStore.TrySaveConsignment(doc, out _).Should().BeTrue();

        var retry = await svc.ReturnAsync("A");

        retry.Done.Should().BeTrue(retry.Text);
        gw.ReturnCalls.Should().HaveCount(2);
        var item = ((IEnumerable<Dictionary<string, object?>>)gw.ReturnCalls[1].Body["items"]!).Single();
        item["qty"].Should().Be("4", "пересчитано по свежему непроданному: 10 − 6 продано");
        gw.ReturnCalls[1].Key.Should().NotBe(gw.ReturnCalls[0].Key, "это новый возврат, а не повтор старого");
        gw.Receipts["A"].Lines[0].Returned.Should().Be(4, "не 6 и не 10: остаток не ушёл в минус");
        PurchasesStore.Consignments().Single().Returns.Should().ContainSingle(r => r.Done);
    }

    [Fact]
    public async Task Review7_2_HangingReturn_ReachedServer_IsClosedAsPosted_EvenIfSalesGrew()
    {
        using var mem = Memory();
        var gw = One().Sell("p1", T0.AddDays(1), 4);
        gw.ReturnFailure = n => n == 1 ? new HttpRequestException("reset") : null;
        gw.ApplyReturnBeforeFailure = true; // дошёл
        var svc = Service(gw);
        (await svc.ReturnAsync("A", 6)).Done.Should().BeFalse();
        gw.Sell("p1", T0.AddDays(2), 2);

        var retry = await svc.ReturnAsync("A");

        retry.Done.Should().BeTrue();
        gw.ReturnCalls.Should().HaveCount(1, "«возвращено» на сервере уже выросло — второй раз не отправляем");
        gw.Receipts["A"].Lines[0].Returned.Should().Be(6);
    }

    // ---- дыра №3: сначала расходуется свой товар, потом консигнация

    [Fact]
    public void Review7_3_Fifo_OwnStockSoldFirst_WhenItLayOnShelfBefore()
    {
        var lots = new[] { new ConsignmentLot("A", T0, 10) };
        // на полке 100 своих + 10 консигнации = 110; продали 10 — это свой товар, консигнация не тронута
        var result = ConsignmentFifo.Allocate(lots, [new ConsignmentSaleEvent(T0.AddDays(1), 10, 110)]);
        result["A"].Should().Be(0, "свой товар лежал раньше и продаётся первым");
    }

    [Fact]
    public void Review7_3_Fifo_OwnStockRunsOut_ThenConsignmentIsSold()
    {
        var lots = new[] { new ConsignmentLot("A", T0, 10) };
        // своих осталось 3, консигнации 10 (на полке 13); продали 8 — 3 своих и 5 консигнации
        var result = ConsignmentFifo.Allocate(lots, [new ConsignmentSaleEvent(T0.AddDays(1), 8, 13)]);
        result["A"].Should().Be(5);
    }

    [Fact]
    public void Review7_3_Fifo_WithoutStockBefore_BehavesAsBefore()
    {
        var lots = new[] { new ConsignmentLot("A", T0, 10) };
        ConsignmentFifo.Allocate(lots, [new ConsignmentSaleEvent(T0.AddDays(1), 10)])["A"].Should().Be(10, "остаток не известен — как раньше, с консигнации");
    }

    [Fact]
    public void Review7_3_Fifo_StockBeforeSecondSale_CountsConsignmentAlreadySold()
    {
        var lots = new[] { new ConsignmentLot("A", T0, 10) };
        var result = ConsignmentFifo.Allocate(lots,
        [
            new ConsignmentSaleEvent(T0.AddDays(1), 5, 15),  // своих 5, консигнации 10: продали 5 — свои
            new ConsignmentSaleEvent(T0.AddDays(2), 7, 10),  // своих 0, консигнации 10: продали 7 — консигнация
        ]);
        result["A"].Should().Be(7);
    }

    [Fact]
    public async Task Review7_3_Service_SalesWithoutStockBefore_AreNotRead_AndMoneyClosedWithReason()
    {
        using var mem = Memory();
        var gw = One();
        gw.SalesUnreadable.Add("p1"); // «Before» в истории нет — шлюз вернёт null, как настоящий при продаже без остатка до
        var st = (await Service(gw).LoadAsync()).Items.Single();
        st.SoldKnown.Should().BeFalse();
        st.CanCharge.Should().BeFalse();
        st.CanReturn.Should().BeFalse();
    }

    // ---- дыра №4: упаковки и штуки

    private static IDisposable Packs(string productId, double perPack)
    {
        var old = ConsignmentRules.PackSizeResolver;
        ConsignmentRules.PackSizeResolver = id => string.Equals(id, productId, StringComparison.OrdinalIgnoreCase) ? perPack : 0;
        return new Restore(() => ConsignmentRules.PackSizeResolver = old);
    }

    [Fact]
    public void Review7_4_Calc_PackLine_IsCountedInPieces_AndPricedPerPiece()
    {
        // 2 коробки по 12 шт, цена 1200 за коробку (100 за штуку), продано 5 штук
        var doc = new ConsignmentDoc { Id = "A", Lines = [new ConsignmentLine { ProductId = "p1", Name = "Товар", Qty = 2, Price = 1200, ReceiptLineId = "la", PackSize = 12 }] };
        var st = ConsignmentCalc.Build(doc, true, new Dictionary<string, double> { ["p1"] = 5 }, "", serverCharges: []);
        st.SoldQty.Should().Be(5, "продажи — в штуках");
        st.UnsoldQty.Should().Be(19, "24 штуки получено − 5 продано");
        st.ToChargeQty.Should().Be(5);
        st.ToChargeAmount.Should().Be(500, "5 штук × 100 за штуку, а не 5 × 1200");
    }

    [Fact]
    public void Review7_4_Calc_PieceLine_WithoutPack_IsUnchanged()
    {
        var doc = new ConsignmentDoc { Id = "A", Lines = [new ConsignmentLine { ProductId = "p1", Qty = 10, Price = 100, ReceiptLineId = "la" }] };
        var st = ConsignmentCalc.Build(doc, true, new Dictionary<string, double> { ["p1"] = 4 }, "", serverCharges: []);
        st.UnsoldQty.Should().Be(6);
        st.ToChargeAmount.Should().Be(400);
    }

    [Fact]
    public async Task Review7_4_Service_PackReceipt_ChargeInPiecePrice_ReturnInPacks()
    {
        using var mem = Memory();
        using var packs = Packs("p1", 12);
        var gw = One(2, 1200).Sell("p1", T0.AddDays(1), 12); // 2 коробки по 12, продана одна коробка штуками
        var svc = Service(gw);

        var st = (await svc.LoadAsync()).Items.Single();
        st.SoldQty.Should().Be(12);
        st.UnsoldQty.Should().Be(12);
        st.ToChargeAmount.Should().Be(1200, "12 штук × 100");

        var limit = await svc.ReturnLimitAsync("A");
        limit.Known.Should().BeTrue();
        limit.UnsoldByLine["la"].Should().Be(1, "в единицах строки прихода — коробках: 12 шт = 1 коробка");

        var ret = await svc.ReturnAsync("A", 12);
        ret.Done.Should().BeTrue(ret.Text);
        var item = ((IEnumerable<Dictionary<string, object?>>)gw.ReturnCalls.Single().Body["items"]!).Single();
        item["qty"].Should().Be("1", "серверу — коробки, как в приходе");
        (await svc.LoadAsync()).Items.Single().UnsoldQty.Should().Be(0);
    }

    [Fact]
    public async Task Review7_4_Service_PackReceipt_ChargeSendsPiecePriceAmount()
    {
        using var mem = Memory();
        using var packs = Packs("p1", 12);
        var gw = One(2, 1200).Sell("p1", T0.AddDays(1), 6);
        var result = await Service(gw).ChargeAsync("A", 600);
        result.Done.Should().BeTrue(result.Text);
        gw.DebtCalls.Single().Amount.Should().Be(600, "6 штук × 100 за штуку");
    }
}
