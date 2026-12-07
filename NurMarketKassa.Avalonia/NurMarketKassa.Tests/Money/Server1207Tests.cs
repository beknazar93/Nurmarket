using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-07 (сервер bek0712): отмена ревизии сервером, быстрый приход одной суммой, консигнация (признак и партии), последний поставщик одним запросом,
/// касса расхода при оплате поставщику. Сервер подменён.</summary>
public sealed class Server1207Tests : IDisposable
{
    private readonly FakeNurCrmServer _fake = new();

    public void Dispose() => _fake.Dispose();

    // ------------------------------------------------------------------ отмена акта

    [Fact]
    public async Task Void_sends_the_reason_and_reads_replayed_and_reverted()
    {
        _fake.Json("POST", "/api/main/inventory/sessions/s1/void/", 200, "{\"replayed\":true,\"reverted\":[{\"product\":\"p1\"}]}");
        var api = await LoggedInAsync(_fake);

        var result = await new InventoryApiService(api).VoidSessionAsync("s1", "ошибся");

        result!.Replayed.Should().BeTrue();
        result.RevertedProductIds.Should().Equal("p1");
        BodyOf(Requests(_fake, "POST", "/void/").Should().ContainSingle().Subject)["reason"]!.GetValue<string>().Should().Be("ошибся");
    }

    [Fact]
    public async Task Void_on_an_old_server_returns_null()
    {
        _fake.Error("POST", "/api/main/inventory/sessions/s1/void/", 404);
        var api = await LoggedInAsync(_fake);

        (await new InventoryApiService(api).VoidSessionAsync("s1", "ошибся")).Should().BeNull();
    }

    // ------------------------------------------------------------------ быстрый приход

    private static QuickReceiptServerRequest Quick(string payment, bool drawer = false, double paid = 0) =>
        new("s1", "0123456789abcdef0123", "БП-2026-000001", 5000, payment, paid, new DateTime(2027, 1, 6), new DateTime(2026, 12, 7), "НК-15", "привезли",
            "box-1", drawer ? "shift-1" : null, drawer);

    [Fact]
    public void Quick_receipt_body_names_the_money_source_only_when_money_leaves()
    {
        var drawer = QuickReceiptApi.Body(Quick("cash", drawer: true));
        drawer["kind"].Should().Be("quick");
        drawer["total_amount"].Should().Be("5000.00");
        drawer["create_deal"].Should().Be(true);
        drawer["shift"].Should().Be("shift-1");
        drawer["cashbox"].Should().Be("box-1");
        drawer.Should().NotContainKey("first_due_date");

        var company = QuickReceiptApi.Body(Quick("prepayment", paid: 1000));
        company["paid_amount"].Should().Be("1000.00");
        company["cashbox"].Should().Be("box-1");
        company.Should().NotContainKey("shift");

        var debt = QuickReceiptApi.Body(Quick("debt"));
        debt.Should().NotContainKey("cashbox").And.NotContainKey("shift");
        debt["first_due_date"].Should().Be("2027-01-06");
    }

    [Fact]
    public async Task Quick_receipt_is_sent_with_the_same_key_and_found_by_its_tag()
    {
        _fake.Json("POST", "/api/main/suppliers/s1/receipt/", 200, "{\"receipt_id\":\"r1\",\"cashflow_id\":\"c1\",\"deal_id\":\"d1\"}");
        var api = await LoggedInAsync(_fake);

        var answer = await QuickReceiptApi.PostAsync(api, Quick("cash"));
        await QuickReceiptApi.PostAsync(api, Quick("cash"));

        answer.Should().Be(new QuickReceiptServerAnswer("r1", "c1", "d1"));
        var sent = Requests(_fake, "POST", "/suppliers/s1/receipt/");
        sent.Select(r => Header(r, "Idempotency-Key")).Distinct().Should().ContainSingle("повтор не создаёт второй приход");
        BodyOf(sent[0])["comment"]!.GetValue<string>().Should().Contain(QuickReceiptApi.Tag("0123456789abcdef0123"));
    }

    [Theory]
    [InlineData(404, "{}")]
    [InlineData(400, "{\"items\":[\"Этот список не может быть пустым.\"]}")]
    public async Task Quick_receipt_on_an_old_server_falls_back(int status, string body)
    {
        _fake.Json("POST", "/api/main/suppliers/s1/receipt/", status, body);
        var api = await LoggedInAsync(_fake);

        (await QuickReceiptApi.PostAsync(api, Quick("debt"))).Should().BeNull();
    }

    [Fact]
    public async Task Quick_receipt_refusal_is_not_mistaken_for_an_old_server()
    {
        _fake.Json("POST", "/api/main/suppliers/s1/receipt/", 400, "{\"code\":\"total_amount_invalid\"}");
        var api = await LoggedInAsync(_fake);

        await FluentActions.Awaiting(() => QuickReceiptApi.PostAsync(api, Quick("debt"))).Should().ThrowAsync<ApiException>();
        ApiErrorParser.Friendly("quick_receipt_not_editable").Should().Be(QuickReceiptApi.NotEditableText());
    }

    // ------------------------------------------------------------------ консигнация

    private static readonly DateTime At = new(2026, 12, 1, 10, 0, 0);

    private static ConsignmentDoc Doc(string id, DateTime at, double qty, double returned = 0, double packSize = 0) => new()
    {
        Id = id, ReceivedAt = at,
        Lines = { new ConsignmentLine { ProductId = "p", Qty = qty, Price = 10, ReceiptLineId = "line-" + id, Returned = returned, PackSize = packSize } },
    };

    private static StockBatch Batch(string doc, double qtyIn, double sold) =>
        new("b-" + doc, qtyIn, qtyIn - sold, 10, null, null, "", "", At, "", "line-" + doc, true, sold);

    private static Dictionary<string, double> ByOrder(params (string Doc, double Sold)[] rows) => rows.ToDictionary(r => r.Doc, r => r.Sold);

    [Fact]
    public void Batches_say_which_delivery_was_sold()
    {
        var docs = new[] { Doc("A", At, 10) };
        // по порядку (свой товар раньше) вышло бы 0, а сервер списал 4 из партии поставщика
        var sold = ConsignmentBatches.Sold(docs, "p", new[] { Batch("A", 10, 4) }, new[] { new ConsignmentSaleEvent(At.AddHours(1), 9) }, ByOrder(("A", 0)));

        sold!["A"].Should().Be(4);
    }

    [Fact]
    public void Goods_returned_to_the_supplier_and_written_off_are_not_counted_as_sold()
    {
        var docs = new[] { Doc("A", At, 10, returned: 3) };
        // из партии ушло 8: 3 вернули поставщику, а продаж всего 4 — остальное не продажа
        var sold = ConsignmentBatches.Sold(docs, "p", new[] { Batch("A", 10, 8) }, new[] { new ConsignmentSaleEvent(At.AddHours(1), 4) }, ByOrder(("A", 4)));

        sold!["A"].Should().Be(4);
    }

    [Fact]
    public void Packs_are_converted_to_pieces()
    {
        var docs = new[] { Doc("A", At, 2, packSize: 10) };

        var sold = ConsignmentBatches.Sold(docs, "p", new[] { Batch("A", 2, 0.5) }, new[] { new ConsignmentSaleEvent(At.AddHours(1), 5) }, ByOrder(("A", 5)));

        sold!["A"].Should().Be(5);
    }

    [Fact]
    public void A_delivery_without_its_own_batch_keeps_the_old_calculation()
    {
        var docs = new[] { Doc("A", At, 10), Doc("B", At.AddDays(1), 5) };

        ConsignmentBatches.Sold(docs, "p", new[] { Batch("A", 10, 4) }, new[] { new ConsignmentSaleEvent(At.AddHours(1), 4) }, ByOrder(("A", 4), ("B", 0)))
            .Should().BeNull("у второго прихода партии нет — смешивать способы нельзя");
    }

    [Fact]
    public void The_server_flag_marks_consignment_and_is_sent_with_the_marker()
    {
        var receipt = new SupplierReceipt("r1", "s1", "Альфа", "", At, 0, 0, 0, Array.Empty<SupplierReceiptLine>(), Consignment: true);
        ConsignmentRules.IsConsignment(receipt, null).Should().BeTrue();

        var body = new Dictionary<string, object?>();
        PurchaseReceivingService.AddSupplierDocParts(body, new ReceivingPostState { UserComment = ConsignmentRules.WithMarker("до пятницы") }, new List<string>());
        body["consignment"].Should().Be(true);

        var plain = new Dictionary<string, object?>();
        PurchaseReceivingService.AddSupplierDocParts(plain, new ReceivingPostState { UserComment = "обычный" }, new List<string>());
        plain.Should().NotContainKey("consignment");
    }

    [Fact]
    public void Batches_are_read_with_the_receipt_line_and_old_ones_stay_empty()
    {
        var rows = ServerStock.ParseBatches(JsonDocument.Parse(
            "[{\"id\":\"a\",\"qty_in\":\"10\",\"qty_left\":\"6\",\"receipt_item_id\":\"l1\",\"consignment\":true,\"sold_qty\":\"4\"},{\"id\":\"b\",\"qty_in\":5,\"qty_left\":5}]").RootElement);

        rows.Single(b => b.Id == "a").Should().Match<StockBatch>(b => b.ReceiptItemId == "l1" && b.Consignment && b.SoldQty == 4);
        rows.Single(b => b.Id == "b").Should().Match<StockBatch>(b => b.ReceiptItemId == "" && !b.Consignment && b.SoldQty == null);
    }

    // ------------------------------------------------------------------ последний поставщик

    [Fact]
    public async Task Last_suppliers_are_read_in_one_request()
    {
        _fake.Json("GET", "/api/main/products/last-suppliers/", 200,
            "{\"count\":1,\"results\":[{\"product_id\":\"p1\",\"supplier_id\":\"s2\"}],\"without_receipts\":[\"p2\"]}");
        var api = await LoggedInAsync(_fake);

        var map = await new SupplierApiService(api).GetLastSuppliersAsync(new[] { "p1", "p2" });

        map.Should().Equal(new Dictionary<string, string> { ["p1"] = "s2" });
        Requests(_fake, "GET", "/last-suppliers/").Should().ContainSingle();
    }

    [Fact]
    public async Task Last_suppliers_on_an_old_server_return_null()
    {
        _fake.Error("GET", "/api/main/products/last-suppliers/", 404);
        var api = await LoggedInAsync(_fake);

        (await new SupplierApiService(api).GetLastSuppliersAsync(new[] { "p1" })).Should().BeNull();
    }

    // ------------------------------------------------------------------ касса расхода

    private void StubCashboxes() => _fake.Json("GET", "/api/construction/cashboxes/", 200,
        "[{\"id\":\"var\",\"name\":\"Переменные расходы\",\"role\":\"expense_variable\"},{\"id\":\"main\",\"name\":\"Основная касса компании\",\"role\":\"pos_main\"}]");

    [Fact]
    public void The_company_till_is_the_debt_one_then_the_main_one()
    {
        static IReadOnlyList<JsonElement> Rows(string json) => JsonDocument.Parse(json).RootElement.EnumerateArray().ToList();

        CompanyCashbox.Pick(Rows("[{\"id\":\"m\",\"name\":\"Основная\"},{\"id\":\"d\",\"name\":\"Долги\",\"role\":\"debt\"}]")).Should().Be("d");
        CompanyCashbox.Pick(Rows("[{\"id\":\"v\",\"name\":\"Расходы\",\"role\":\"expense_variable\"},{\"id\":\"p\",\"name\":\"Касса\",\"cashbox_role\":\"pos_main\"}]")).Should().Be("p");
        CompanyCashbox.Pick(Rows("[{\"id\":\"v\",\"name\":\"Расходы\",\"role\":\"expense_variable\"}]")).Should().BeNull("кассу выберет сервер, как раньше");
    }

    [Fact]
    public async Task Supplier_debt_payments_name_the_till_or_the_shift()
    {
        StubCashboxes();
        _fake.Json("POST", "/api/main/clients/s1/pay-supplier-debt/", 200, "{\"paid\":\"100\"}");
        _fake.Json("POST", "/api/main/clients/s1/deals/d1/pay/", 200, "{\"ok\":true}");
        var api = await LoggedInAsync(_fake);
        var suppliers = new SupplierApiService(api);

        await suppliers.PaySupplierDebtAsync("s1", 100, "cash", "k-company", "");
        await suppliers.PaySupplierDebtAsync("s1", 100, "cash", "k-shift", "", default, "shift-1");
        await suppliers.PayInstallmentAsync("s1", "d1", "i1", "k-part", "");

        var debt = Requests(_fake, "POST", "/pay-supplier-debt/");
        BodyOf(debt[0])["cashbox"]!.GetValue<string>().Should().Be("main");
        BodyOf(debt[1])["shift"]!.GetValue<string>().Should().Be("shift-1");
        BodyOf(debt[1]).ContainsKey("cashbox").Should().BeFalse();
        BodyOf(Requests(_fake, "POST", "/deals/d1/pay/").Single())["cashbox"]!.GetValue<string>().Should().Be("main");
    }
}
