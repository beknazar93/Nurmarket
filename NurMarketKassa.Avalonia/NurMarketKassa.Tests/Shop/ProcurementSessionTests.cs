using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-19 (ТЗ «ИИ-закупщик», этап 1, исполнитель C; тесты приёмки 8.13–8.16): сеанс окна «ИИ-закупщик» без интерфейса — правки количества, выбор по мин. сумме,
/// черновик (ничего не отправляется), повторный сбор не затирает правку владельца, отправка и «не привезли», перенос к более дешёвому поставщику.
/// Журнал закупок — во временной папке теста (настоящие данные не трогаются).</summary>
[Collection("UserPreferences")]
public sealed class ProcurementSessionTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 19, 15, 0, 0);
    private readonly bool _readOnly = PurchasesStore.ReadOnly;
    private readonly string? _dir = PurchasesStore.DataDirOverride;
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "proc-session-" + Guid.NewGuid().ToString("N")[..8]);

    public ProcurementSessionTests()
    {
        Directory.CreateDirectory(_tmp);
        PurchasesStore.ReadOnly = false;
        PurchasesStore.DataDirOverride = _tmp;
    }

    public void Dispose()
    {
        PurchasesStore.ReadOnly = _readOnly;
        PurchasesStore.DataDirOverride = _dir;
        try { Directory.Delete(_tmp, true); } catch (IOException) { /* временная папка */ }
    }

    private static List<PlannerSale> Daily(string id, double qty, int days) =>
        Enumerable.Range(0, days).Select(d => new PlannerSale(id, qty, Now.Date.AddDays(-d).AddHours(12).ToUniversalTime())).ToList();

    private static ProcurementSettings Settings()
    {
        var s = new ProcurementSettings();
        s.Normalize();
        return s;
    }

    private static ProcurementProduct Sugar(double price = 100) => new("p1", "Сахар", "шт", false, 10, price, Rule: new PlannerOrderRule(12, 0));

    /// <summary>Снимок: поставщик А (срок 2, раз в 7 дней, мин. сумма 3000), сахар по 100: 3 в день, остаток 10 → заказ 24 шт (2 400).</summary>
    private static ProcurementSnapshot Snapshot(SupplierPriceBook? book = null, double minSum = 3000, params ProcurementSupplier[] extra)
    {
        var settings = Settings();
        var ctx = new ProcurementContext(Now, Daily("p1", 3, 28), Array.Empty<PlannerReceipt>(), new Dictionary<string, double>(), settings);
        var sup = new ProcurementSupplier("A", "Ата-Тех", 2, 7, minSum, "+996700111222");
        var plans = ProcurementPlanner.Plan(ctx, [new ProcurementSupplierInput(sup, [Sugar()])]);
        return new ProcurementSnapshot(Now, plans, settings, book ?? new SupplierPriceBook(), [], [], suppliers: new[] { sup }.Concat(extra).ToList());
    }

    private ProcurementDraftLedger Ledger() => new(_tmp);

    [Fact]
    public void Session_shows_order_sum_shortfall_and_default_AsIs()
    {
        var s = Snapshot().CreateSessions(Ledger()).Should().ContainSingle().Subject;
        s.Choice.Should().Be(ProcurementMinSumChoice.AsIs, "сверх расчёта без владельца ничего не добавляем");
        s.Positions.Should().Be(1);
        s.Total.Should().Be(2400);
        s.Shortfall.Should().Be(600, "мин. сумма 3000 − заказ 2400");
        s.Rows[0].Qty.Should().Be(24);
        s.HasNoPrice.Should().BeFalse();
    }

    [Fact]
    public void Owner_can_change_quantity_and_remove_a_line()
    {
        var s = Snapshot().CreateSessions(Ledger()).Single();
        s.SetQty("p1", 30);
        s.Rows[0].Edited.Should().BeTrue();
        s.Total.Should().Be(3000);
        s.Shortfall.Should().Be(0);
        s.SetQty("p1", -5);
        s.Positions.Should().Be(0, "отрицательное количество — строки нет");
        s.SetQty("p1", double.NaN);
        s.Total.Should().Be(0);
    }

    [Fact]
    public void Wait_choice_leaves_the_supplier_without_lines()
    {
        var s = Snapshot().CreateSessions(Ledger()).Single();
        s.SetChoice(ProcurementMinSumChoice.Wait);
        s.Positions.Should().Be(0);
        s.SetChoice(ProcurementMinSumChoice.AsIs);
        s.Positions.Should().Be(1);
    }

    [Fact]
    public void Draft_is_created_not_sent_and_carries_the_agent_as_author()
    {
        var ledger = Ledger();
        var s = Snapshot().CreateSessions(ledger).Single();
        var order = s.SaveDraft(ledger, ProcurementPlanner.DraftAuthor)!;
        order.Status.Should().Be("draft", "отправляет только владелец");
        order.SentAt.Should().BeNull();
        order.Author.Should().Be(ProcurementPlanner.DraftAuthor);
        order.SupplierPhone.Should().Be("+996700111222");
        order.Lines.Should().ContainSingle().Which.Qty.Should().Be(24);
        PurchasesStore.Orders().Should().ContainSingle();
    }

    [Fact]
    public void T8_16_Recollect_keeps_the_owner_edit_24_to_30()
    {
        var ledger = Ledger();
        var first = Snapshot().CreateSessions(ledger).Single();
        first.SaveDraft(ledger);
        // владелец поправил количество в черновике (24 → 30) и сохранил
        var s2 = Snapshot().CreateSessions(ledger).Single();
        s2.ExistingDraftNumber.Should().NotBeNull();
        s2.SetQty("p1", 30);
        s2.SaveDraft(ledger);
        // новый сбор: агент снова насчитал 24, но правка владельца должна остаться
        var s3 = Snapshot().CreateSessions(ledger).Single();
        s3.Rows[0].Qty.Should().Be(30, "окно показывает то, что лежит в черновике");
        s3.Rows[0].Edited.Should().BeTrue();
        s3.SaveDraft(ledger);
        PurchasesStore.Orders().Should().ContainSingle("черновик обновляется, а не дублируется").Which.Lines.Single().Qty.Should().Be(30);
    }

    [Fact]
    public void Line_removed_by_owner_does_not_come_back_on_recollect()
    {
        var ledger = Ledger();
        Snapshot().CreateSessions(ledger).Single().SaveDraft(ledger);
        var draft = PurchasesStore.Orders().Single();
        draft.Lines.Clear(); // владелец убрал строку в «Закупках»
        PurchasesStore.SaveOrder(draft);
        var s3 = Snapshot().CreateSessions(ledger).Single();
        s3.Positions.Should().Be(0, "владелец убрал строку — агент её заново не возвращает");
    }

    [Fact]
    public void T8_13_Send_marks_the_order_sent_and_expects_delivery_by_lead_days()
    {
        var ledger = Ledger();
        var order = Snapshot().CreateSessions(ledger).Single().SaveDraft(ledger)!;
        ProcurementWorkflow.MarkSent(order.Id);
        var sent = PurchasesStore.Order(order.Id)!;
        sent.Status.Should().Be("sent");
        sent.SentAt.Should().NotBeNull();
        ProcurementWorkflow.ExpectedDate(sent, 2).Should().Be(sent.SentAt!.Value.Date.AddDays(2), "ожидаем в день отправки + срок поставки");
    }

    [Fact]
    public void T8_14_Not_delivered_order_is_found_after_the_expected_date()
    {
        var late = new PurchaseOrder { Id = "o1", Number = "ПЗ-1", SupplierId = "A", Status = "sent", SentAt = new DateTime(2026, 12, 15, 10, 0, 0), UpdatedAt = new DateTime(2026, 12, 15) };
        late.Lines.Add(new PurchaseOrderLine { ProductId = "p1", Name = "Сахар", Qty = 24, Price = 100 });
        var ontime = new PurchaseOrder { Id = "o2", Number = "ПЗ-2", SupplierId = "A", Status = "sent", SentAt = new DateTime(2026, 12, 18, 10, 0, 0), UpdatedAt = new DateTime(2026, 12, 18) };
        ontime.Lines.Add(new PurchaseOrderLine { ProductId = "p1", Name = "Сахар", Qty = 24, Price = 100 });
        var got = new PurchaseOrder { Id = "o3", Number = "ПЗ-3", SupplierId = "A", Status = "sent", SentAt = new DateTime(2026, 12, 10, 10, 0, 0), UpdatedAt = new DateTime(2026, 12, 10) };
        got.Lines.Add(new PurchaseOrderLine { ProductId = "p1", Name = "Сахар", Qty = 24, ReceivedQty = 24, Price = 100 });
        var draft = new PurchaseOrder { Id = "o4", Number = "ПЗ-4", SupplierId = "A", Status = "draft", UpdatedAt = new DateTime(2026, 12, 1) };
        draft.Lines.Add(new PurchaseOrderLine { ProductId = "p1", Name = "Сахар", Qty = 24, Price = 100 });

        var found = ProcurementWorkflow.NotDelivered([late, ontime, got, draft], _ => 2, Now);
        found.Should().ContainSingle().Which.Order.Id.Should().Be("o1");
        found[0].ExpectedDate.Should().Be(new DateTime(2026, 12, 17), "отправлен 15.12 + 2 дня; сегодня 19.12");
    }

    [Fact]
    public void Cheaper_at_another_supplier_offers_a_move_and_apply_moves_the_line()
    {
        var book = new SupplierPriceBook();
        book.SetManual("p1", "Сахар", "B", "Сахар-Опт", 70, Now.AddDays(-2));
        var b = new ProcurementSupplier("B", "Сахар-Опт", 1, 7, 0, "+996555000111");
        var snap = Snapshot(book, 3000, b);
        var sessions = snap.CreateSessions(Ledger());
        var offer = snap.MoveOffers(sessions).Should().ContainSingle().Subject;
        offer.SupplierId.Should().Be("B");
        offer.TotalSaving.Should().BeGreaterThan(0);
        snap.ApplyMove(offer, sessions).Should().Be(1);
        sessions.Single(x => x.Supplier.Id == "A").Positions.Should().Be(0, "строка уехала от А");
        var toB = sessions.Single(x => x.Supplier.Id == "B");
        toB.Positions.Should().Be(1);
        toB.Rows[0].Price.Should().Be(70, "по цене нового поставщика");
        toB.Rows[0].Moved.Should().BeTrue();
    }
}
