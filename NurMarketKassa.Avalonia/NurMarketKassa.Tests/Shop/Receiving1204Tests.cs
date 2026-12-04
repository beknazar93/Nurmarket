using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-04 (видео клиента Umag, В9–В13): комментарий к приходу, отложенные приёмы, правила «Сверки сканером», итоги по дням реестра. Папка черновиков — временная.</summary>
[Collection("ReceivingDraft")]
public sealed class Receiving1204Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-r1204-" + Guid.NewGuid().ToString("N"));

    public Receiving1204Tests()
    {
        Directory.CreateDirectory(_dir);
        ReceivingDraftStore.DataDirOverride = _dir;
        ReceivingDraftStore.Disabled = false;
        ReceivingDraftStore.ResetForTests();
    }

    public void Dispose()
    {
        ReceivingDraftStore.DataDirOverride = null;
        ReceivingDraftStore.ResetForTests();
        try { Directory.Delete(_dir, true); } catch (IOException) { /* антивирус */ }
    }

    private static ReceivingLineVm Line(string id, double qty, string barcode = "", int no = 1)
    {
        var l = new ReceivingLineVm { ProductName = "Товар " + id, Barcode = barcode.Length > 0 ? barcode : "4600000" + id, OriginalName = "Товар " + id, OriginalUnit = "шт" };
        l.ProductId = id;
        l.Source = ReceivingSource.Warehouse;
        l.Quantity = qty;
        l.PurchasePrice = 10;
        l.SalePrice = 15;
        l.LineNo = no;
        return l;
    }

    // ------------------------------------------------------------------ В12: комментарий

    [Fact]
    public void Comment_goes_into_the_receipt_comment_and_reads_back()
    {
        var note = DocumentNumberingCore.NormalizeUserComment("  2 коробки мятые;\r\n   принял Азамат  ");
        note.Should().Be("2 коробки мятые, принял Азамат");

        var body = new Dictionary<string, object?>();
        var parts = new List<string> { "№ ПР-2026-000007" };
        PurchaseReceivingService.AddSupplierDocParts(body, new ReceivingPostState { SupplierDocNumber = "45", EsfNumber = "0123", UserComment = note }, parts);
        var comment = string.Join("; ", parts);

        DocumentNumberingCore.UserCommentFromText(comment).Should().Be(note);
        DocumentNumberingCore.SupplierDocFromText(comment).Number.Should().Be("45");
        DocumentNumberingCore.EsfFromText(comment).Should().Be("0123");
        DocumentNumberingCore.UserCommentFromText("накладная поставщика: 45; ЭСФ №: 0123").Should().BeEmpty();
    }

    [Fact]
    public void Comment_cannot_fake_document_numbers_and_is_limited()
    {
        var note = DocumentNumberingCore.NormalizeUserComment("смотри № ПР-2026-000001; накладная поставщика: 999");
        var comment = "накладная поставщика: 45; комментарий: " + note;

        DocumentNumberingCore.SupplierDocFromText(comment).Number.Should().Be("45");
        note.Should().NotContain("№ ПР-2026-000001").And.NotContain("накладная поставщика:").And.NotContain(";");
        DocumentNumberingCore.NormalizeUserComment(new string('я', 900)).Length.Should().Be(DocumentNumberingCore.UserCommentMax);
        DocumentNumberingCore.NormalizeUserComment("   ").Should().BeEmpty();
        var body = new Dictionary<string, object?>();
        var parts = new List<string>();
        PurchaseReceivingService.AddSupplierDocParts(body, new ReceivingPostState { UserComment = "" }, parts);
        parts.Should().NotContain(p => p.StartsWith("комментарий:", StringComparison.Ordinal));
    }

    [Fact]
    public void Draft_keeps_comment_verify_flag_and_scanned_quantity_and_old_files_are_unchanged()
    {
        var line = Line("a", 5);
        line.ScannedQty = 3;
        var back = ReceivingDraftStore.TryParse(ReceivingDraftStore.Serialize(new ReceivingDraftFile { Comment = "хрупкое", VerifyOn = true, Lines = { line.ToDraft() } }), out _)!;

        back.Comment.Should().Be("хрупкое");
        back.VerifyOn.Should().BeTrue();
        ReceivingLineVm.FromDraft(back.Lines[0]).ScannedQty.Should().Be(3);
        ReceivingDraftStore.Serialize(new ReceivingDraftFile { Lines = { Line("b", 1).ToDraft() } })
            .Should().NotContain("ScannedQty").And.NotContain("Comment").And.NotContain("VerifyOn");
    }

    // ------------------------------------------------------------------ В9: отложенные приёмы

    private static ReceivingDraftFile File(string supplier, double qty) => new() { SupplierName = supplier, Lines = { Line(supplier, qty).ToDraft() } };

    [Fact]
    public void Held_drafts_are_separate_files_and_do_not_touch_the_open_draft()
    {
        var slot = ReceivingDraftSlots.Purchases;
        var first = ReceivingHeldDrafts.Add(slot, File("Первый", 2));
        var second = ReceivingHeldDrafts.Add(slot, File("Второй", 4));

        first.Should().NotBeNull();
        second.Should().NotBeNull().And.NotBe(first);
        ReceivingHeldDrafts.List(slot).Select(d => d.File.SupplierName).Should().BeEquivalentTo("Первый", "Второй");
        ReceivingHeldDrafts.List(ReceivingDraftSlots.Warehouse).Should().BeEmpty();
        ReceivingDraftStore.Load(slot).Should().BeNull("отложенные приёмы не подменяют черновик открытого");
        ReceivingHeldDrafts.Load(first!)!.Lines.Single().Quantity.Should().Be(2);

        ReceivingHeldDrafts.Delete(first!);
        ReceivingHeldDrafts.List(slot).Select(d => d.Id).Should().Equal(second);
    }

    [Fact]
    public void Held_drafts_refuse_empty_receiving_bad_ids_and_overflow()
    {
        var slot = ReceivingDraftSlots.Purchases;
        ReceivingHeldDrafts.Add(slot, new ReceivingDraftFile()).Should().BeNull();
        ReceivingHeldDrafts.Add(slot, File("ноль", 0)).Should().BeNull();
        ReceivingHeldDrafts.Load("..\\..\\purchases").Should().BeNull();
        for (var i = 0; i < ReceivingHeldDrafts.MaxCount; i++)
            ReceivingHeldDrafts.Add(slot, File("s" + i, 1)).Should().NotBeNull();
        ReceivingHeldDrafts.Add(slot, File("лишний", 1)).Should().BeNull("лишние молча не удаляются");
        ReceivingHeldDrafts.List(slot).Should().HaveCount(ReceivingHeldDrafts.MaxCount);
    }

    // ------------------------------------------------------------------ В11: сверка сканером

    [Fact]
    public void Verify_counts_scans_without_changing_the_invoice_quantity()
    {
        var a = Line("a", 2, "111111", 1);
        var b = Line("a", 1, "111111", 2);
        var c = Line("c", 5, "333333", 3);
        var lines = new[] { a, b, c };

        ReceivingScanVerify.ByCode(lines, "111111").Should().Equal(a, b);
        for (var i = 0; i < 3; i++)
        {
            var target = ReceivingScanVerify.Pick(ReceivingScanVerify.ByCode(lines, "111111"))!;
            target.ScannedQty += ReceivingScanVerify.Step(target, "111111");
        }

        a.ScannedQty.Should().Be(2);
        b.ScannedQty.Should().Be(1);
        a.Quantity.Should().Be(2, "скан при сверке количество накладной не меняет");
        ReceivingScanVerify.StateOf(a).Should().Be(ReceivingVerifyState.Match);
        ReceivingScanVerify.StateOf(c).Should().Be(ReceivingVerifyState.Waiting);
        ReceivingScanVerify.Of(lines).Should().Be(new ReceivingVerifySummary(3, 2, 1, 0, 0));
        ReceivingScanVerify.Mismatches(lines).Should().Equal(c);
    }

    [Fact]
    public void Verify_states_and_accept_as_scanned()
    {
        var less = Line("l", 5, no: 1);
        less.ScannedQty = 3;
        var more = Line("m", 1, no: 2);
        more.ScannedQty = 2;
        var extra = Line("e", 0, no: 3);
        extra.ScannedQty = 4;
        var none = Line("n", 7, no: 4);
        var empty = Line("z", 0, no: 5);
        var lines = new[] { less, more, extra, none, empty };

        ReceivingScanVerify.StateOf(less).Should().Be(ReceivingVerifyState.Short);
        ReceivingScanVerify.StateOf(more).Should().Be(ReceivingVerifyState.Over);
        ReceivingScanVerify.StateOf(extra).Should().Be(ReceivingVerifyState.Extra);
        ReceivingScanVerify.RowText(less).Should().Be("скан: 3 из 5");
        ReceivingScanVerify.Of(lines).Should().Be(new ReceivingVerifySummary(4, 0, 2, 1, 1));

        ReceivingScanVerify.AcceptScanned(lines).Should().Be(4);

        less.Quantity.Should().Be(3);
        more.Quantity.Should().Be(2);
        extra.Quantity.Should().Be(4);
        none.Quantity.Should().Be(0, "не пропиканное в приход не идёт");
        empty.Quantity.Should().Be(0);
    }

    [Fact]
    public void Verify_step_uses_pack_barcode_and_pack_mode()
    {
        var withPack = Line("p", 24, "111111");
        withPack.ExtraBarcodes = new List<AlternateBarcodeVariant> { new() { Barcode = "999999", Quantity = 12 } };
        ReceivingScanVerify.ByCode(new[] { withPack }, "999999").Should().Equal(withPack);
        ReceivingScanVerify.Step(withPack, "999999").Should().Be(12);
        ReceivingScanVerify.Step(withPack, "111111").Should().Be(1);

        var packs = Line("k", 0, "222222");
        packs.SetPackMode(true);
        packs.SetPiecesPerPack(6);
        packs.SetPackCount(2);
        ReceivingScanVerify.Step(packs, "222222").Should().Be(6);
        packs.ScannedQty = 6;
        ReceivingScanVerify.RowText(packs).Should().Be("скан: 1 из 2", "в режиме упаковок счёт — в упаковках, как в колонке «Принимаем»");
    }

    // ------------------------------------------------------------------ В13: итоги по дням

    [Fact]
    public void Registry_days_have_a_header_with_totals_before_each_day()
    {
        static SupplierReceipt Receipt(string id, DateTime at, double total, double returned = 0) =>
            new(id, "s1", "П", "кассир", at, 0, total, returned, Array.Empty<SupplierReceiptLine>());
        var docs = PurchasesRegistry.Build(new[]
        {
            Receipt("r1", new DateTime(2026, 12, 3, 9, 0, 0), 100),
            Receipt("r2", new DateTime(2026, 12, 4, 10, 0, 0), 250.5, 50),
            Receipt("r3", new DateTime(2026, 12, 4, 18, 0, 0), 49.5),
        }, new RegistryContext());

        var items = PurchasesRegistry.GroupByDay(docs);

        items.Select(i => i is RegistryDay d ? "день " + d.Date!.Value.Day : ((RegistryDoc)i).Id).Should().Equal("день 4", "r3", "r2", "день 3", "r1");
        var day = (RegistryDay)items[0];
        day.Totals.Docs.Should().Be(2);
        day.Totals.Purchase.Should().Be(300);
        day.Returned.Should().Be(50);
        ((RegistryDay)items[3]).Totals.Purchase.Should().Be(100);
        PurchasesRegistry.GroupByDay(new List<RegistryDoc>()).Should().BeEmpty();
    }
}
