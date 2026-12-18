using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-17: «Отчёт по ТМЗ» (оборотная ведомость, GET api/main/stock/turnover/): терпимый разбор ответа, итоги, листание страниц, признак сервера.
/// Форма ответа — предложенная Умару (ответа пока нет), поэтому разбор не должен падать на строках, пустых полях и чужих типах.</summary>
[Collection("ServerFeatures")]
public sealed class StockTurnoverTests : IDisposable
{
    public StockTurnoverTests() => ServerCapabilities.SetFeaturesForTests();

    public void Dispose() => ServerCapabilities.ResetMemoryForTests();

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private const string Full = """
        {"results":[
          {"product_id":"p1","name":"Чайник Bosch","barcode":"4600001","unit":"шт","category":"Бытовая техника",
           "opening_qty":12,"opening_cost":6000.5,
           "incoming_qty":40,"incoming_cost":20000,"incoming":{"receipt":{"qty":38,"cost":19000},"customer_return":{"qty":2,"cost":1000},"transfer_in":{"qty":0,"cost":0}},
           "outgoing_qty":34,"outgoing_cost":17000,"outgoing":{"sale":{"qty":31,"cost":15500},"writeoff":{"qty":3,"cost":1500}},
           "closing_qty":18,"closing_cost":9000.5},
          {"product_id":"p2","name":"Утюг","barcode":"","unit":"шт","category":{"name":"Бытовая техника"},
           "opening_qty":0,"opening_cost":0,"incoming_qty":5,"incoming_cost":2500,"outgoing_qty":0,"outgoing_cost":0,"closing_qty":5,"closing_cost":2500}
        ],
        "totals":{"opening_qty":12,"opening_cost":6000.5,"incoming_qty":45,"incoming_cost":22500,"outgoing_qty":34,"outgoing_cost":17000,"closing_qty":23,"closing_cost":11500.5},
        "next":null}
        """;

    [Fact]
    public void Parse_full_response_reads_rows_breakdown_and_totals()
    {
        var d = J(Full);
        var rows = StockTurnoverApi.ParseRows(d);

        rows.Should().HaveCount(2);
        var r = rows[0];
        r.ProductId.Should().Be("p1");
        r.Name.Should().Be("Чайник Bosch");
        r.Barcode.Should().Be("4600001");
        r.Unit.Should().Be("шт");
        r.Category.Should().Be("Бытовая техника");
        r.Sums.Should().Be(new TurnoverSums(12, 6000.5m, 40, 20000, 34, 17000, 18, 9000.5m));
        // нулевые виды отброшены, остальные — с количеством и суммой
        r.Incoming.Should().BeEquivalentTo(new[] { new TurnoverKind("receipt", 38, 19000), new TurnoverKind("customer_return", 2, 1000) });
        r.Outgoing.Should().BeEquivalentTo(new[] { new TurnoverKind("sale", 31, 15500), new TurnoverKind("writeoff", 3, 1500) });
        rows[1].Category.Should().Be("Бытовая техника", "категория может быть объектом {name}");

        StockTurnoverApi.ParseTotals(d).Should().Be(new TurnoverSums(12, 6000.5m, 45, 22500, 34, 17000, 23, 11500.5m));
    }

    [Fact]
    public void Parse_without_breakdown_gives_empty_lists_and_zero_for_missing_fields()
    {
        var rows = StockTurnoverApi.ParseRows(J("""{"results":[{"product_id":"p9","name":"Без разбивки","incoming_qty":3,"incoming_cost":300}]}"""));

        var r = rows.Should().ContainSingle().Subject;
        r.Incoming.Should().BeEmpty();
        r.Outgoing.Should().BeEmpty();
        r.Sums.IncomingQty.Should().Be(3);
        r.Sums.IncomingCost.Should().Be(300);
        r.Sums.OpeningQty.Should().Be(0);
        r.Sums.ClosingCost.Should().BeNull("сервер сумму не дал — «—», а не 0");
        r.Sums.HasCost.Should().BeTrue();
        r.Unit.Should().BeEmpty();
        r.Category.Should().BeEmpty();
    }

    [Fact]
    public void Parse_accepts_numbers_as_strings_and_array_breakdown()
    {
        var rows = StockTurnoverApi.ParseRows(J("""
            [{"id":"p1","title":"Молоко","opening_qty":"10.500","opening_cost":"1 050,25","incoming_qty":"4","incoming_cost":"400.00",
              "incoming":[{"kind":"receipt","qty":"4","cost":"400"}],"outgoing":{"sale":"2"},"outgoing_qty":"2","outgoing_cost":"x","closing_qty":"12.5","closing_cost":null}]
            """));

        var r = rows.Should().ContainSingle().Subject;
        r.Name.Should().Be("Молоко");
        r.Sums.OpeningQty.Should().Be(10.5m);
        r.Sums.OpeningCost.Should().Be(1050.25m);
        r.Sums.IncomingCost.Should().Be(400m);
        r.Sums.OutgoingCost.Should().BeNull("нечисловая строка — «нет суммы», а не падение");
        r.Sums.ClosingCost.Should().BeNull();
        r.Incoming.Should().ContainSingle().Which.Should().Be(new TurnoverKind("receipt", 4, 400));
        r.Outgoing.Should().ContainSingle().Which.Should().Be(new TurnoverKind("sale", 2, 0), "число вместо объекта — только количество");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{"results":[]}""")]
    [InlineData("""{"results":null}""")]
    [InlineData("\"text\"")]
    [InlineData("""{"results":[1,"a",null,{}]}""")]
    public void Parse_empty_or_foreign_shapes_give_no_rows(string json)
    {
        var d = J(json);
        StockTurnoverApi.ParseRows(d).Should().BeEmpty();
        StockTurnoverApi.ParseTotals(d).Should().BeNull("сервер итог не прислал — касса его не выдумывает");
    }

    [Fact]
    public void Totals_of_rows_are_a_plain_sum_of_server_figures()
    {
        var rows = StockTurnoverApi.ParseRows(J(Full));

        var sum = rows.Aggregate(TurnoverSums.Zero, (a, r) => a + r.Sums);

        sum.Should().Be(new TurnoverSums(12, 6000.5m, 45, 22500, 34, 17000, 23, 11500.5m));
        sum.Should().Be(StockTurnoverApi.ParseTotals(J(Full)));
    }

    [Fact]
    public void Next_page_follows_next_then_count_and_page_size()
    {
        StockTurnoverApi.HasNextPage(J("""{"results":[{}],"next":"https://x/?page=2"}"""), 1, 1).Should().BeTrue();
        StockTurnoverApi.HasNextPage(J("""{"results":[{}],"next":null}"""), 1, 1).Should().BeFalse();
        StockTurnoverApi.HasNextPage(J("""{"count":3,"page_size":2,"results":[{},{}]}"""), 2, 2).Should().BeTrue();
        StockTurnoverApi.HasNextPage(J("""{"count":3,"page_size":2,"results":[{}]}"""), 3, 1).Should().BeFalse();
        StockTurnoverApi.HasNextPage(J("[{}]"), 1, 1).Should().BeFalse("обычный массив — одна страница");
        StockTurnoverApi.HasNextPage(J("""{"next":"x","results":[]}"""), 0, 0).Should().BeFalse("пустая страница — стоп");
    }

    [Fact]
    public async Task Fetch_sends_period_and_pages_and_collects_all_pages()
    {
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/api/main/stock/turnover/").UsingMethod("GET").WithParam("page", "1"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody(
                """{"count":3,"results":[{"product_id":"p1","name":"А","closing_qty":1,"closing_cost":10},{"product_id":"p2","name":"Б","closing_qty":2,"closing_cost":20}],"totals":{"closing_qty":6,"closing_cost":60},"next":"https://x/?page=2"}"""));
        server.Given(Request.Create().WithPath("/api/main/stock/turnover/").UsingMethod("GET").WithParam("page", "2"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody(
                """{"count":3,"results":[{"product_id":"p3","name":"В","closing_qty":3,"closing_cost":30}],"totals":{"closing_qty":6,"closing_cost":60},"next":null}"""));
        var api = await LoggedIn(server);

        var report = await StockTurnoverApi.FetchAsync(new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), api: api);

        report.Should().NotBeNull();
        report!.Rows.Select(r => r.ProductId).Should().Equal("p1", "p2", "p3");
        report.ServerTotals!.ClosingCost.Should().Be(60);
        var calls = server.LogEntries.Where(e => e.RequestMessage.Path == "/api/main/stock/turnover/").ToList();
        calls.Should().HaveCount(2);
        calls[0].RequestMessage.Query!["date_from"].Should().Contain("2026-01-01");
        calls[0].RequestMessage.Query!["date_to"].Should().Contain("2026-12-31");
        calls[0].RequestMessage.Query!["page_size"].Should().Contain("500");
        calls[0].RequestMessage.Query!.Should().NotContainKey("from").And.NotContainKey("category").And.NotContainKey("only_moved");
        calls[0].RequestMessage.Query!.Should().ContainKey("page_size");
    }

    [Fact]
    public async Task Fetch_returns_null_when_server_does_not_know_the_request()
    {
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/api/main/stock/turnover/").UsingMethod("GET"))
            .RespondWith(Response.Create().WithStatusCode(404).WithHeader("Content-Type", "application/json").WithBody("""{"detail":"Not found."}"""));
        var api = await LoggedIn(server);

        (await StockTurnoverApi.FetchAsync(new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), api: api)).Should().BeNull();
    }

    [Fact]
    public void Server_flag_is_off_until_the_server_announces_it()
    {
        ServerCapabilities.Has(ServerCapabilities.StockTurnover).Should().BeFalse();
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.StockTurnover);
        ServerCapabilities.Has(ServerCapabilities.StockTurnover).Should().BeTrue();
        ServerCapabilities.StockTurnover.Should().Be("stock_turnover");
    }

    [Fact]
    public void Kind_labels_are_known_for_every_server_kind_and_unknown_is_shown_as_is()
    {
        foreach (var kind in new[] { "receipt", "customer_return", "transfer_in", "inventory_surplus", "sale", "writeoff", "supplier_return", "transfer_out", "inventory_shortage", "manual", "other" })
            StockTurnoverLabels.Kind(kind).Should().NotBe(kind, kind);
        StockTurnoverLabels.Kind("something_new").Should().Be("something_new");
    }

    [Fact]
    public void Excel_export_writes_a_file_with_totals_and_breakdown()
    {
        var rows = StockTurnoverApi.ParseRows(J(Full));
        var path = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "turnover-" + Guid.NewGuid().ToString("N")[..8] + ".xlsx");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            StockTurnoverExport.ExportToExcel(path, rows, StockTurnoverApi.ParseTotals(J(Full))!, new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), "Тест", null);

            new FileInfo(path).Length.Should().BeGreaterThan(1000);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ---- настоящая форма ответа сервера (Умар, 17.12, по коду): opening / income / outcome / closing — количество, ledger_since и complete

    private const string RealShape = """
        {"ledger_since":"2026-03-01","complete":false,"count":2,"page":1,"page_size":500,
         "results":[{"product":"p1","opening":"10.000","income":"5","outcome":"3","closing":"12"},
                    {"product":"p2","opening":0,"income":0,"outcome":2,"closing":-2}]}
        """;

    [Fact]
    public void Parse_real_server_shape_reads_quantities_without_costs_names_or_totals()
    {
        var d = J(RealShape);
        var rows = StockTurnoverApi.ParseRows(d);

        rows.Select(r => r.ProductId).Should().Equal("p1", "p2");
        rows[0].Name.Should().BeEmpty("сервер названия не присылает — его подставит каталог кассы");
        rows[0].Sums.Should().Be(new TurnoverSums(10, null, 5, null, 3, null, 12, null));
        rows[1].Sums.ClosingQty.Should().Be(-2);
        rows.Should().OnlyContain(r => !r.Sums.HasCost);
        StockTurnoverApi.ParseTotals(d).Should().BeNull();
        StockTurnoverApi.ParseComplete(d).Should().BeFalse();
        StockTurnoverApi.ParseLedgerSince(d).Should().Be("2026-03-01");
        StockTurnoverApi.ParseComplete(J("{}")).Should().BeNull();
        StockTurnoverApi.ParseComplete(J("""{"complete":"true"}""")).Should().BeTrue();
    }

    [Fact]
    public void Parse_accepts_product_as_nested_object_and_other_name_fields()
    {
        var rows = StockTurnoverApi.ParseRows(J("""
            {"results":[{"product":{"id":"p7","name":"Сахар","barcode":"123","unit":"кг","category":{"name":"Продукты"}},"opening":1,"income":2,"outcome":1,"closing":2},
                        {"product_id":"p8","product_name":"Соль","opening":0,"income":1,"outcome":0,"closing":1}]}
            """));

        rows[0].Should().Match<StockTurnoverRow>(r => r.ProductId == "p7" && r.Name == "Сахар" && r.Barcode == "123" && r.Unit == "кг" && r.Category == "Продукты");
        rows[1].Should().Match<StockTurnoverRow>(r => r.ProductId == "p8" && r.Name == "Соль");
    }

    [Fact]
    public void Enrich_fills_name_barcode_unit_category_from_catalog_but_keeps_what_server_sent()
    {
        var rows = StockTurnoverApi.ParseRows(J("""{"results":[{"product":"p1","opening":1},{"product":"p2","name":"От сервера","opening":1},{"product":"zz","opening":1}]}"""));
        var catalog = new Dictionary<string, TurnoverProductInfo>
        {
            ["p1"] = new("Молоко 1 л", "4600", "шт", "Молочное"),
            ["p2"] = new("Из каталога", "4601", "шт", "Молочное"),
        };

        var res = StockTurnoverApi.Enrich(rows, id => catalog.GetValueOrDefault(id));

        res[0].Should().Match<StockTurnoverRow>(r => r.Name == "Молоко 1 л" && r.Barcode == "4600" && r.Unit == "шт" && r.Category == "Молочное");
        res[1].Name.Should().Be("От сервера");
        res[1].Barcode.Should().Be("4601");
        res[2].Name.Should().BeEmpty("в каталоге товара нет — остаётся id, окно покажет его");
        StockTurnoverApi.Enrich(rows, _ => throw new InvalidOperationException("каталог недоступен")).Should().HaveCount(3, "сбой каталога не роняет отчёт");
    }

    [Fact]
    public async Task Fetch_real_shape_gives_incomplete_flag_ledger_date_and_names_from_catalog()
    {
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/api/main/stock/turnover/").UsingMethod("GET"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody(RealShape));
        var api = await LoggedIn(server);

        var report = await StockTurnoverApi.FetchAsync(new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), api: api,
            lookup: id => id == "p1" ? new TurnoverProductInfo("Молоко", "4600", "шт", "Молочное") : null);

        report.Should().NotBeNull();
        report!.Complete.Should().BeFalse();
        report.LedgerSince.Should().Be("2026-03-01");
        report.ServerTotals.Should().BeNull();
        report.Rows[0].Name.Should().Be("Молоко");
        report.Rows[1].ProductId.Should().Be("p2");
        // итоги количества — простое сложение серверных чисел, суммы остаются «нет»
        var total = report.Rows.Aggregate(TurnoverSums.Zero, (a, r) => a + r.Sums);
        total.Should().Be(new TurnoverSums(10, null, 5, null, 5, null, 10, null));
        total.HasCost.Should().BeFalse();
    }

    [Fact]
    public void Incomplete_warning_names_the_ledger_date_in_all_languages_and_works_without_date()
    {
        StockTurnoverLabels.IncompleteWarning("2026-03-01").Should().Contain("01.03.2026");
        StockTurnoverLabels.IncompleteWarning("2026-03-01T00:00:00Z").Should().Contain("01.03.2026");
        StockTurnoverLabels.IncompleteWarning(null).Should().NotBeNullOrWhiteSpace().And.NotContain("{");
    }

    [Fact]
    public void Banner_needed_when_complete_false_or_period_starts_before_ledger()
    {
        StockTurnoverLabels.IsIncomplete(false, null, new DateTime(2026, 12, 1)).Should().BeTrue();
        StockTurnoverLabels.IsIncomplete(true, "2026-11-14", new DateTime(2026, 1, 1)).Should().BeTrue("период раньше журнала, даже если сервер сказал complete=true");
        StockTurnoverLabels.IsIncomplete(null, "2026-11-14", new DateTime(2026, 1, 1)).Should().BeTrue();
        StockTurnoverLabels.IsIncomplete(true, "2026-11-14", new DateTime(2026, 11, 14)).Should().BeFalse();
        StockTurnoverLabels.IsIncomplete(null, null, new DateTime(2026, 1, 1)).Should().BeFalse("сервер ничего не сказал");
    }

    // ---- полная форма (сервер дополнит ответ: суммы, разбивка, totals) — разбор уже готов, плюс сочетание с короткими полями

    [Fact]
    public void Parse_full_future_shape_with_costs_breakdown_totals_and_complete()
    {
        var d = J("""
            {"ledger_since":"2026-11-14","complete":true,
             "results":[{"product":"p1","name":"Чайник","opening":"12","opening_cost":"6000","income":"40","income_cost":"20000","income_by_type":{"receipt":40},
                         "incoming":{"receipt":{"qty":40,"cost":20000}},"outcome":"34","outcome_cost":"17000","outgoing":{"sale":{"qty":34,"cost":17000}},"closing":"18","closing_cost":"9000"}],
             "totals":{"opening":12,"opening_cost":6000,"income":40,"income_cost":20000,"outcome":34,"outcome_cost":17000,"closing":18,"closing_cost":9000}}
            """);

        var r = StockTurnoverApi.ParseRows(d).Should().ContainSingle().Subject;

        r.Sums.Should().Be(new TurnoverSums(12, 6000, 40, 20000, 34, 17000, 18, 9000));
        r.Sums.HasCost.Should().BeTrue();
        r.Incoming.Should().ContainSingle().Which.Should().Be(new TurnoverKind("receipt", 40, 20000));
        r.Outgoing.Should().ContainSingle().Which.Should().Be(new TurnoverKind("sale", 34, 17000));
        StockTurnoverApi.ParseTotals(d).Should().Be(r.Sums);
        StockTurnoverApi.ParseComplete(d).Should().BeTrue();
    }

    // ---- окончательная форма (Умар 17.12, отчёт в бою): revaluation_cost, no_cost, negative, разбивка с manual/other, totals, costs_hidden, deleted_products_with_movement

    private const string FinalShape = """
        {"ledger_since":"2026-11-14","complete":true,"costs_hidden":false,"deleted_products_with_movement":3,"count":2,
         "results":[
           {"product_id":"p1","name":"Чайник","barcode":"4600001","unit":"шт","category":"Техника",
            "opening_qty":"10","opening_cost":"1000.005","incoming_qty":"5","incoming_cost":"550.5",
            "incoming":{"receipt":{"qty":4,"cost":440.4},"manual":{"qty":1,"cost":110.1},"other":{"qty":0,"cost":0}},
            "outgoing_qty":"3","outgoing_cost":"300","outgoing":{"sale":{"qty":2,"cost":200},"writeoff":{"qty":0,"cost":0},"other":{"qty":1,"cost":100}},
            "revaluation_cost":"49.495","closing_qty":"12","closing_cost":"1300","no_cost":false,"negative":false},
           {"product_id":"p2","name":"Утюг","barcode":"","unit":"шт","category":"Техника",
            "opening_qty":0,"opening_cost":0,"incoming_qty":0,"incoming_cost":0,"outgoing_qty":2,"outgoing_cost":0,"revaluation_cost":0,"closing_qty":-2,"closing_cost":0,"no_cost":true,"negative":true}],
         "totals":{"opening_qty":10,"opening_cost":1000.005,"incoming_qty":5,"incoming_cost":550.5,"outgoing_qty":5,"outgoing_cost":300,"revaluation_cost":49.495,"closing_qty":10,"closing_cost":1300}}
        """;

    [Fact]
    public void Parse_final_shape_reads_revaluation_flags_breakdown_manual_other_totals_and_deleted()
    {
        var d = J(FinalShape);
        var rows = StockTurnoverApi.ParseRows(d);

        rows.Should().HaveCount(2);
        var r = rows[0];
        r.Sums.RevaluationCost.Should().Be(49.495m, "суммы не округляем при разборе — округляем при показе");
        r.Sums.OpeningCost.Should().Be(1000.005m);
        r.NoCost.Should().BeFalse();
        r.Negative.Should().BeFalse();
        r.Incoming.Select(k => k.Kind).Should().Equal("receipt", "manual");
        r.Outgoing.Select(k => k.Kind).Should().Equal("sale", "other");
        rows[1].NoCost.Should().BeTrue();
        rows[1].Negative.Should().BeTrue();
        rows[1].Sums.ClosingQty.Should().Be(-2);
        var totals = StockTurnoverApi.ParseTotals(d)!;
        totals.RevaluationCost.Should().Be(49.495m);
        // всегда верно: начало + приход − расход + переоценка = конец
        (totals.OpeningCost + totals.IncomingCost - totals.OutgoingCost + totals.RevaluationCost).Should().Be(totals.ClosingCost);
        StockTurnoverApi.ParseDeleted(d).Should().Be(3);
        StockTurnoverApi.ParseFlag(d, "costs_hidden").Should().BeFalse();
        // суммирование строк переносит и переоценку
        rows.Aggregate(TurnoverSums.Zero, (a, x) => a + x.Sums).RevaluationCost.Should().Be(49.495m);
    }

    [Fact]
    public void Parse_costs_hidden_gives_null_costs()
    {
        var d = J("""{"costs_hidden":true,"results":[{"product_id":"p1","name":"А","opening_qty":1,"opening_cost":null,"incoming_qty":2,"incoming_cost":null,"outgoing_qty":0,"outgoing_cost":null,"revaluation_cost":null,"closing_qty":3,"closing_cost":null}],"totals":{"opening_qty":1,"opening_cost":null,"incoming_qty":2,"incoming_cost":null,"outgoing_qty":0,"outgoing_cost":null,"revaluation_cost":null,"closing_qty":3,"closing_cost":null}}""");

        StockTurnoverApi.ParseFlag(d, "costs_hidden").Should().BeTrue();
        StockTurnoverApi.ParseRows(d).Single().Sums.HasCost.Should().BeFalse();
        StockTurnoverApi.ParseTotals(d)!.HasCost.Should().BeFalse();
        StockTurnoverApi.ParseDeleted(d).Should().BeNull();
    }

    [Fact]
    public async Task Fetch_sends_server_filters_and_reads_report_level_fields()
    {
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/api/main/stock/turnover/").UsingMethod("GET"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody(FinalShape));
        var api = await LoggedIn(server);

        var report = await StockTurnoverApi.FetchAsync(new DateTime(2026, 12, 1), new DateTime(2026, 12, 31), category: "cat-7", search: "чай", api: api, onlyMoved: true, lookup: _ => null);

        report!.DeletedWithMovement.Should().Be(3);
        report.CostsHidden.Should().BeFalse();
        report.Complete.Should().BeTrue();
        report.ServerTotals!.ClosingCost.Should().Be(1300);
        var q = server.LogEntries.Single(e => e.RequestMessage.Path == "/api/main/stock/turnover/").RequestMessage.Query!;
        q["date_from"].Should().Contain("2026-12-01");
        q["date_to"].Should().Contain("2026-12-31");
        q["category"].Should().Contain("cat-7");
        q["search"].Should().Contain("чай");
        q["only_moved"].Should().Contain("1");
        q["page_size"].Should().Contain("500");
    }

    [Fact]
    public async Task Categories_with_ids_are_loaded_from_server()
    {
        using var server = WireMockServer.Start();
        server.Given(Request.Create().WithPath("/api/main/categories/").UsingMethod("GET"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("""{"results":[{"id":"c1","name":"Техника"},{"id":"c2","name":"Чайники","parent":"c1"}]}"""));
        var api = await LoggedIn(server);

        var cats = await StockTurnoverApi.CategoriesAsync(api);

        cats.Select(c => (c.Id, c.Name)).Should().Equal(("c1", "Техника"), ("c2", "Чайники"));
    }

    [Fact]
    public void Texts_for_hidden_costs_deleted_and_revaluation_are_translated()
    {
        StockTurnoverLabels.CostsHiddenText.Should().NotBeNullOrWhiteSpace();
        StockTurnoverLabels.DeletedText(5).Should().Contain("5");
        StockTurnoverLabels.Revaluation.Should().NotBeNullOrWhiteSpace();
        StockTurnoverLabels.Kind("manual").Should().NotBe("manual");
        StockTurnoverLabels.Kind("other").Should().NotBe("other");
    }

    [Fact]
    public void Excel_export_with_revaluation_marks_and_breakdown_writes_a_file()
    {
        var d = J(FinalShape);
        var rows = StockTurnoverApi.ParseRows(d);
        var path = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "turnover-fin-" + Guid.NewGuid().ToString("N")[..8] + ".xlsx");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            StockTurnoverExport.ExportToExcel(path, rows, StockTurnoverApi.ParseTotals(d)!, new DateTime(2026, 12, 1), new DateTime(2026, 12, 31), "Тест", null, StockTurnoverLabels.DeletedText(3) + ".");

            new FileInfo(path).Length.Should().BeGreaterThan(1000);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Excel_export_without_costs_and_with_warning_still_writes_a_file()
    {
        var rows = StockTurnoverApi.ParseRows(J(RealShape));
        var path = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "turnover-nc-" + Guid.NewGuid().ToString("N")[..8] + ".xlsx");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            StockTurnoverExport.ExportToExcel(path, rows, rows.Aggregate(TurnoverSums.Zero, (a, r) => a + r.Sums), new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), "Тест", null,
                StockTurnoverLabels.IncompleteWarning("2026-03-01"));

            new FileInfo(path).Length.Should().BeGreaterThan(1000);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static NurMarketApiClient Client(WireMockServer server) => new(new AppSettings { ApiBaseUrl = server.Url! });

    private static async Task<NurMarketApiClient> LoggedIn(WireMockServer server)
    {
        server.Given(Request.Create().WithPath("/api/users/auth/login/").UsingMethod("POST"))
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"access\":\"a\",\"refresh\":\"r\",\"user\":{\"id\":\"u\"}}"));
        var api = Client(server);
        await api.LoginAsync("a@b.kg", "12345678");
        return api;
    }
}
