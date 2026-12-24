using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Tests.Basket;
using NurMarketKassa.Tests.Helpers;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-19 («Учёт мяса по тушам», ответ Умара 18–19.12): выбор туши в строке чека. carcass_id попадает в тело pos/checkout ТОЛЬКО если кассир выбрал тушу (и модуль не выключен);
/// деньги от него не меняются; досылка из очереди его сохраняет; warnings[carcass_fallback] разбирается и даёт текст кассиру; 403 carcasses_disabled прячет кнопку «Туша…»; список туш разбирается терпимо.</summary>
[Collection("ServerFeatures")]
public sealed class CarcassSaleTests : IDisposable
{
    private static readonly string ProductId = Guid.NewGuid().ToString();
    private static readonly string OtherId = Guid.NewGuid().ToString();

    public CarcassSaleTests() => ServerCarcasses.ResetForTests();

    public void Dispose() => ServerCarcasses.ResetForTests();

    private static JsonObject Line(string product, double qty, double price, string? carcass = null, string? number = null)
    {
        var line = new JsonObject { ["product_id"] = product, ["server_is_weight"] = false, ["product_name"] = "Говядина", ["quantity"] = qty, ["unit_price"] = price, ["line_total"] = qty * price };
        if (carcass is not null)
            line["carcass_id"] = carcass;
        if (number is not null)
            line["carcass_number"] = number;
        return line;
    }

    private static string Cart(params JsonObject[] lines) => new JsonObject { ["items"] = new JsonArray(lines.Select(l => (JsonNode)l).ToArray()) }.ToJsonString();

    private static JsonObject? Body(string cart) =>
        QuickCheckoutBody.TryBuild(cart, "cash", "1000", null, null, Guid.NewGuid().ToString(), null, false, null, false, out _);

    private static List<JsonObject> Items(JsonObject body) => body["items"]!.AsArray().Select(n => n!.AsObject()).ToList();

    [Fact]
    public void Body_WithoutChosenCarcass_HasNoCarcassField()
    {
        var items = Items(Body(Cart(Line(ProductId, 2, 100)))!);
        items.Should().ContainSingle();
        items[0].ContainsKey("carcass_id").Should().BeFalse("кассир тушу не выбирал — поле не шлётся, сервер списывает по FIFO");
    }

    [Fact]
    public void Body_WithChosenCarcass_CarriesCarcassId_AndMoneyIsTheSame()
    {
        var plain = Body(Cart(Line(ProductId, 2, 100)))!;
        var chosen = Body(Cart(Line(ProductId, 2, 100, "c-42", "12")))!;

        var item = Items(chosen).Single();
        item["carcass_id"]!.GetValue<string>().Should().Be("c-42");
        item.ContainsKey("carcass_number").Should().BeFalse("номер — только для показа на кнопке, на сервер не уходит");
        item["qty"]!.GetValue<string>().Should().Be(Items(plain).Single()["qty"]!.GetValue<string>());
        item["price"]!.GetValue<string>().Should().Be(Items(plain).Single()["price"]!.GetValue<string>());
        QuickCheckoutBody.ComputeTotal(chosen).Should().Be(QuickCheckoutBody.ComputeTotal(plain), "carcass_id не влияет на цену и итог");
    }

    [Fact]
    public void Body_LinesOfOneProductWithDifferentCarcasses_AreMerged_FirstCarcassKept()
    {
        // 2026-12-19 (ответ Умара 19.12, п. 1): две строки одного товара с разными carcass_id сервер отклонил бы (400 carcass_conflict) — сливаем, carcass_id первой строки.
        var two = Items(Body(Cart(Line(ProductId, 1, 100, "c1"), Line(ProductId, 2, 100, "c2")))!);
        two.Should().ContainSingle();
        two[0]["qty"]!.GetValue<string>().Should().Be("3");
        two[0]["carcass_id"]!.GetValue<string>().Should().Be("c1");
        var mixed = Items(Body(Cart(Line(ProductId, 1, 100), Line(ProductId, 2, 100, "c1")))!);
        mixed.Should().ContainSingle();
        mixed[0]["carcass_id"]!.GetValue<string>().Should().Be("c1", "туша хотя бы у одной строки — остаётся");
        var merged = Items(Body(Cart(Line(ProductId, 1, 100, "c1"), Line(ProductId, 2, 100, "c1")))!);
        merged.Should().ContainSingle();
        merged[0]["qty"]!.GetValue<string>().Should().Be("3");
        merged[0]["carcass_id"]!.GetValue<string>().Should().Be("c1");
    }

    [Fact]
    public void Body_SameProductDifferentPrice_CarcassIdOnlyOnFirstLine()
    {
        var items = Items(Body(Cart(Line(ProductId, 1, 100, "c1"), Line(ProductId, 2, 120, "c2")))!);
        items.Should().HaveCount(2);
        items[0]["carcass_id"]!.GetValue<string>().Should().Be("c1");
        items[1].ContainsKey("carcass_id").Should().BeFalse("у остальных строк товара поля нет — сервер спишет по FIFO");
    }

    [Fact]
    public void Body_WhenModuleIsKnownOff_DropsCarcassId_AndQuoteBodyNeverHasIt()
    {
        var cart = Cart(Line(ProductId, 2, 100, "c-42"));
        ServerCarcasses.ModuleOverrideForTests = false;
        Items(Body(cart)!).Single().ContainsKey("carcass_id").Should().BeFalse("модуль выключен — устаревшая метка в чеке продажу не ломает");

        ServerCarcasses.ModuleOverrideForTests = true;
        Items(Body(cart)!).Single()["carcass_id"]!.GetValue<string>().Should().Be("c-42");
        using var doc = JsonDocument.Parse(cart);
        QuickCheckoutBody.TryBuildUnmerged(doc.RootElement, out _)!.Single()!.AsObject().ContainsKey("carcass_id").Should().BeFalse("pos/quote/ поле не получает");
    }

    [Fact]
    public void OfflineReplayBody_KeepsCarcassId()
    {
        var entry = new OfflineSaleEntry { CartJson = Cart(Line(ProductId, 2, 100, "c-42", "12"), Line(OtherId, 1, 50)), PaymentMethod = "cash", CashReceived = "250.00", CreatedAt = DateTimeOffset.Now.AddMinutes(-20) };

        var body = SyncService.BuildQuickReplayBody(entry)!;

        body["offline"]!.GetValue<bool>().Should().BeTrue();
        var items = Items(body);
        items.Single(i => i["product"]!.GetValue<string>() == ProductId)["carcass_id"]!.GetValue<string>().Should().Be("c-42", "досылка из очереди передаёт выбранную тушу");
        items.Single(i => i["product"]!.GetValue<string>() == OtherId).ContainsKey("carcass_id").Should().BeFalse();
    }

    [Fact]
    public void CartEditor_SetLineCarcass_StoresAndClearsTheChoice()
    {
        var cart = new CartService();
        CartTestHelper.StartEmptyCart(cart);
        cart.AddItem(CartTestHelper.CreateProduct("p1", "Говядина", 100m), 2);
        var id = cart.Items.Single().Id!;

        ReceiptSnapshotCartEditor.SetLineCarcass(cart, id, "c-42", "12").Should().BeTrue();
        var line = CartDisplayHelper.EnumerateItems(cart.Root).Single();
        ReceiptSnapshotCartEditor.CarcassIdOf(line).Should().Be("c-42");
        ReceiptSnapshotCartEditor.CarcassNumberOf(line).Should().Be("12");
        cart.Items.Single().LineTotal.Should().Be(200m, "выбор туши сумму строки не меняет");
        ReceiptSnapshotCartEditor.SetLineCarcass(cart, id, "c-42", "12").Should().BeFalse("то же самое — ничего не изменилось");

        ReceiptSnapshotCartEditor.SetLineCarcass(cart, id, null, null).Should().BeTrue("«Авто (FIFO)» — метка снимается");
        ReceiptSnapshotCartEditor.CarcassIdOf(CartDisplayHelper.EnumerateItems(cart.Root).Single()).Should().BeNull();
    }

    // ───────────────────────────── warnings[carcass_fallback] ─────────────────────────────

    [Fact]
    public void Warnings_CarcassFallback_IsParsed_AndExplainedToTheCashier()
    {
        ServerCarcasses.SetForTests([new ServerCarcass("c-42", "12", new DateTime(2026, 12, 10), 80m, [ProductId], true)]);
        using var doc = JsonDocument.Parse("""{"id":"s1","total":"200.00","warnings":[{"code":"carcass_fallback","index":1,"carcass_id":"c-42"},{"code":"lines_merged","index":0,"into":0}]}""");

        var warnings = CheckoutWarnings.Parse(doc.RootElement);

        var fallback = warnings.Single(w => w.Code == CheckoutWarnings.CarcassFallback);
        (fallback.Index, fallback.CarcassId).Should().Be((1, "c-42"));
        CheckoutWarnings.Describe(warnings).Should().Contain("carcass_fallback").And.Contain("c-42");
        var note = CheckoutWarnings.CarcassFallbackNote(warnings)!;
        note.Should().Contain("12", "номер туши из списка").And.Contain("2", "строка N = index + 1").And.Contain("по очереди прихода").And.NotContain("FIFO"); // 2026-12-22: без «FIFO»
        CheckoutWarnings.CarcassFallbackNote(CheckoutWarnings.Parse(JsonDocument.Parse("""{"warnings":[{"code":"lines_merged","index":0,"into":1}]}""").RootElement)).Should().BeNull();
    }

    [Fact]
    public void Warnings_CarcassFallback_GoesToTheSentNoteOfAQueuedReceipt()
    {
        using var doc = JsonDocument.Parse("""{"warnings":[{"code":"carcass_fallback","index":0,"carcass_id":"c-42"}]}""");
        var cart = Cart(Line(ProductId, 2, 100, "c-42"));

        OutboxSentNotes.BuildText("e1", doc.RootElement.Clone(), cart).Should().Contain("по очереди прихода").And.NotContain("FIFO").And.Contain("Говядина"); // 2026-12-22
    }

    // ───────────────────────────── список туш и модуль ─────────────────────────────

    [Fact]
    public void List_IsParsedTolerantly_AndOnlyOpenCarcassesOfTheProductAreOffered()
    {
        using var doc = JsonDocument.Parse($$"""
            {"results":[
              {"id":"c2","number":"13","arrived_at":"2026-12-12T08:00:00Z","remaining_weight":"40.500","product":"{{ProductId}}","status":"open"},
              {"id":"c1","number":"12","arrived_at":"2026-12-10T08:00:00Z","remaining_weight":80,"parts":[{"product":"{{ProductId}}"},{"product_id":"{{OtherId}}"}]},
              {"id":"c3","number":"11","arrived_at":"2026-12-01T08:00:00Z","remaining_weight":0,"product":"{{ProductId}}"},
              {"id":"c4","number":"10","product":"{{ProductId}}","status":"closed","remaining_weight":5},
              {"number":"no-id","product":"{{ProductId}}"}
            ]}
            """);
        ServerCarcasses.ModuleOverrideForTests = true;

        var all = ServerCarcasses.Parse(doc.RootElement);
        all.Should().HaveCount(4, "туша без id пропускается");
        ServerCarcasses.SetForTests(all);

        ServerCarcasses.ForProduct(ProductId).Select(c => c.Id).Should().Equal("c1", "c2");
        ServerCarcasses.ForProduct(ProductId)[1].RemainingKg.Should().Be(40.5m);
        ServerCarcasses.HasFor(OtherId).Should().BeTrue("часть c1 — и другой товар");
        ServerCarcasses.HasFor("unknown").Should().BeFalse();
        ServerCarcasses.Parse(JsonDocument.Parse("""[{"id":"x","product_id":"p"}]""").RootElement).Should().ContainSingle("список без обёртки тоже годится");
        ServerCarcasses.Parse(JsonDocument.Parse("{}").RootElement).Should().BeEmpty();
    }

    [Fact]
    public void ModuleOff_NoCarcassButtonForAnyProduct()
    {
        ServerCarcasses.SetForTests([new ServerCarcass("c1", "12", null, 80m, [ProductId], true)]);
        ServerCarcasses.ModuleOverrideForTests = false;

        ServerCarcasses.IsAvailable.Should().BeFalse();
        ServerCarcasses.HasFor(ProductId).Should().BeFalse("модуль «Учёт мяса по тушам» выключен — кнопки нет");
        ServerCarcasses.NeedsRefresh.Should().BeFalse("и сервер не спрашиваем");
    }

    [Fact]
    public async Task Server403CarcassesDisabled_HidesTheButton_WithoutErrors()
    {
        ServerCarcasses.ModuleOverrideForTests = true;
        ServerCarcasses.SetForTests([new ServerCarcass("c1", "12", null, 80m, [ProductId], true)]);
        ServerCarcasses.HasFor(ProductId).Should().BeTrue();
        var calls = 0;
        ServerCarcasses.LoadOverride = _ =>
        {
            calls++;
            throw new ApiException("forbidden", 403, JsonDocument.Parse("""{"code":"carcasses_disabled"}""").RootElement.Clone());
        };

        var changed = await ServerCarcasses.RefreshAsync(force: true);

        changed.Should().BeTrue();
        ServerCarcasses.IsAvailable.Should().BeFalse("сервер сказал: модуль выключен");
        ServerCarcasses.HasFor(ProductId).Should().BeFalse("кнопка «Туша…» скрыта");
        ServerCarcasses.KnownOff.Should().BeTrue();
        ServerCarcasses.NeedsRefresh.Should().BeFalse("повторно не спрашиваем сразу");
        (await ServerCarcasses.RefreshAsync(force: true)).Should().BeFalse();
        calls.Should().Be(1, "второй запрос не ушёл");
    }

    [Fact]
    public async Task Server403PermissionDenied_ForACashier_HidesTheButton_ButKeepsTheModuleOn()
    {
        // 2026-12-19 (ответ Умара 19.12): кассир без права видеть закупку — 403 на список туш; кнопки «Туша…» нет, продажа идёт по FIFO.
        ServerCarcasses.ModuleOverrideForTests = true;
        ServerCarcasses.SetForTests([new ServerCarcass("c1", "12", null, 80m, [ProductId], true)]);
        ServerCarcasses.LoadOverride = _ => throw new ApiException("forbidden", 403, JsonDocument.Parse("""{"code":"permission_denied"}""").RootElement.Clone());

        (await ServerCarcasses.RefreshAsync(force: true)).Should().BeTrue("список был — стал пуст");

        ServerCarcasses.HasFor(ProductId).Should().BeFalse();
        ServerCarcasses.IsAvailable.Should().BeTrue("модуль не выключен — выключено только право");
        ServerCarcasses.NeedsRefresh.Should().BeFalse();
        (await ServerCarcasses.RefreshAsync(force: true)).Should().BeFalse("второй раз список не менялся");
    }

    [Fact]
    public async Task OtherServerErrors_AreSilent_AndKeepTheModuleOn()
    {
        ServerCarcasses.ModuleOverrideForTests = true;
        ServerCarcasses.LoadOverride = _ => throw new ApiException("boom", 500);

        (await ServerCarcasses.RefreshAsync(force: true)).Should().BeFalse();

        ServerCarcasses.IsAvailable.Should().BeTrue("сбой сети/сервера модуль не выключает");
        ServerCarcasses.NeedsRefresh.Should().BeFalse("повтор — по сроку кэша, а не на каждую строку");
    }

    [Fact]
    public async Task Refresh_LoadsTheList_AndReportsChangeOnlyOnce()
    {
        ServerCarcasses.ModuleOverrideForTests = true;
        ServerCarcasses.LoadOverride = _ => Task.FromResult(JsonDocument.Parse($$"""[{"id":"c1","number":"12","product":"{{ProductId}}","remaining_weight":"50"}]""").RootElement.Clone());

        (await ServerCarcasses.RefreshAsync(force: true)).Should().BeTrue();
        ServerCarcasses.HasFor(ProductId).Should().BeTrue();
        ServerCarcasses.NumberOf("c1").Should().Be("12");
        ServerCarcasses.NumberOf("zzz").Should().Be("zzz");
        (await ServerCarcasses.RefreshAsync(force: true)).Should().BeFalse("список тот же — пересобирать строки чека не нужно");
    }

    [Theory]
    [InlineData("carcass_not_found", true)]
    [InlineData("carcass_conflict", true)]
    [InlineData("insufficient_stock", false)]
    public void ServerRefusal_AboutTheChosenCarcass_IsRecognized(string code, bool expected)
    {
        var ex = new ApiException("x", 409, JsonDocument.Parse($$"""{"code":"{{code}}"}""").RootElement.Clone());
        ServerCarcasses.IsRefusal(ex).Should().Be(expected);
    }
}
