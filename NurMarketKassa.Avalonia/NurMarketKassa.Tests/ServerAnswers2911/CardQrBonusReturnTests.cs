using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Tests.Infrastructure;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.ServerAnswers2911;

/// <summary>2026-11-29 (ответ Умара 29.11, уже в бою; поправка владельца: «В безнал входит оплата по QR и переводом — не разделяй!»).
/// 1) Сервер принимает способы «card» и «qr» (в отчёте смены by_payment — отдельными ключами; их присылают и другие устройства). Касса по-прежнему шлёт безнал как transfer и
///    показывает ОДНУ строку «Безналичные»; card, qr и банки обязаны считаться безналом (не наличными и не потеряться), «Карта» и «QR» отдельными строками не показываются.
/// 2) Баллы при возврате сервер считает сам (ret_redeem / ret_earn) — касса их больше не двигает (иначе двойное движение) и показывает подсказку по bonus_return_preview.</summary>
[Collection("UserPreferences")]
public sealed class CardQrNonCashTests : IDisposable
{
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;

    public CardQrNonCashTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _oldLanguage;

    private static ServerShiftReport Report(string json) => ServerShiftReport.TryParse(JsonDocument.Parse(json).RootElement)!;

    [Theory]
    [InlineData("transfer")]
    [InlineData("card")]
    [InlineData("qr")]
    [InlineData("QR")]
    [InlineData(" Card ")]
    [InlineData("mbank")]
    [InlineData("optima")]
    [InlineData("obank")]
    [InlineData("bakai")]
    [InlineData("qr_mbank")]
    [InlineData("noncash")]
    public void NonCashKeys_AreNonCash(string method) => PaymentMethodKinds.IsNonCash(method).Should().BeTrue();

    [Theory]
    [InlineData("cash")]
    [InlineData("mixed")]
    [InlineData("debt")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("offset")]
    public void CashMixedDebtAndEmpty_AreNotNonCash(string? method) => PaymentMethodKinds.IsNonCash(method).Should().BeFalse();

    [Theory]
    [InlineData("card", "transfer")]
    [InlineData("qr", "transfer")]
    [InlineData("transfer", "transfer")]
    [InlineData("QR_mbank", "transfer")]
    [InlineData("mbank", "mbank")]
    [InlineData("optima", "optima")]
    public void ReportKey_CardQrTransferAreOneKey_BanksStay(string method, string expected) => PaymentMethodKinds.ReportKey(method).Should().Be(expected);

    [Fact]
    public void ByPayment_CardAndQr_AreInsideNonCash_NothingBecomesCash()
    {
        var server = Report("""
            {"shift":"s1","status":"closed","sales_count":9,"sales_total":"434.00",
             "by_payment":{"cash":"100.00","transfer":"200.00","card":"50.00","qr":"30.00","mbank":"20.00","optima":"10.00","obank":"5.00","bakai":"4.00","mixed_cash":"10.00","mixed_card":"5.00","debt":"0"}}
            """);

        server.CashTotal.Should().Be(110m, "наличные = cash + наличная часть смешанной, card и qr сюда не попадают");
        server.OtherNonCash.Should().Be(319m, "transfer 200 + card 50 + qr 30 + mbank 20 + optima 10 + obank 5 + bakai 4");
        server.NonCashTotal.Should().Be(324m, "+ безналичная часть смешанной 5");
        var shift = server.ApplyTo(new ShiftModel { Id = "s1" });
        shift.CashSales.Should().Be(110m);
        shift.NonCashSales.Should().Be(324m);
        (shift.CashSales!.Value + shift.NonCashSales!.Value).Should().Be(434m, "наличные + безнал = выручка без долга, ничего не задвоилось");
    }

    [Fact]
    public void ByPayment_OldKeySet_GivesTheSameTotalsAsBefore()
    {
        var server = Report("""{"shift":"s2","sales_count":2,"sales_total":"300","by_payment":{"cash":"100","transfer":"200"}}""");
        server.CashTotal.Should().Be(100m);
        server.NonCashTotal.Should().Be(200m);
    }

    [Fact]
    public void ByPayment_ServerTotalsStayTheRule_WhenKeysSplit()
    {
        // сервер даёт и свои итоги: они главнее суммы ключей (так считают окна смены), ключи card/qr на них не влияют
        var server = Report("""
            {"shift":"s3","sales_count":4,"sales_total":"400.00","by_payment":{"cash":"100.00","card":"150.00","qr":"150.00"},"cash_sales":"100.00","noncash_sales":"300.00"}
            """);
        var shift = server.ApplyTo(new ShiftModel { Id = "s3" });
        shift.NonCashSales.Should().Be(300m);
        shift.CashSales.Should().Be(100m);
    }

    [Fact]
    public void ReportLines_CardQrTransfer_OneLine_NoSeparateCardOrQrLines()
    {
        var server = Report("""
            {"shift":"s4","sales_count":5,"sales_total":"400.00",
             "by_payment":{"transfer":"200.00","card":"50.00","qr":"30.00","mbank":"120.00"},"cash_sales":"0","noncash_sales":"400.00"}
            """);
        var lines = ShiftPaymentReportLines.Build(server.ApplyTo(new ShiftModel { Id = "s4" }), server);

        lines.Should().ContainInOrder("  безналичные: 400.00 сом", "    карта/QR/перевод: 280.00 сом", "    MBank: 120.00 сом");
        lines.Should().NotContain(l => l.Trim().StartsWith("карта:", StringComparison.Ordinal), "«Карта» отдельной строкой не показывается");
        lines.Should().NotContain(l => l.Trim().StartsWith("QR:", StringComparison.Ordinal), "«QR» отдельной строкой не показывается");
        lines.Count(l => l.Contains("безналичные")).Should().Be(1, "одна строка «Безналичные»");
    }

    [Fact]
    public void ReportLines_OnlyCardAndQr_NoBreakdownRepeatingTheTotal()
    {
        var server = Report("""{"shift":"s5","sales_count":2,"sales_total":"80","by_payment":{"card":"50.00","qr":"30.00"},"cash_sales":"0","noncash_sales":"80.00"}""");
        var lines = ShiftPaymentReportLines.Build(server.ApplyTo(new ShiftModel { Id = "s5" }), server);

        lines.Should().Contain("  безналичные: 80.00 сом");
        lines.Should().NotContain(l => l.Contains("карта/QR/перевод"), "карта + QR — одна часть, строка-разбивка повторила бы сумму");
    }

    [Theory]
    [InlineData("card")]
    [InlineData("qr")]
    [InlineData("transfer")]
    [InlineData("pos")]
    public void MethodLabel_CardQrTransfer_ShareOneLabel(string key) =>
        ShiftPaymentReportLines.MethodLabel(key).Should().Be("карта/QR/перевод");

    [Fact]
    public void NonCashMethods_MergesCardQrTransfer_SumUnchanged()
    {
        var server = Report("""{"shift":"s6","sales_count":3,"sales_total":"450","by_payment":{"card":"50","qr":"30","transfer":"200","mbank":"170","cash":"0"}}""");
        var methods = ShiftPaymentReportLines.NonCashMethods(server);

        methods.Should().Equal(("transfer", 280m), ("mbank", 170m));
        methods.Sum(m => m.Amount).Should().Be(server.OtherNonCash);
    }

    [Fact]
    public void PaymentRows_MergeCardQrTransfer_OneRow_TotalUnchanged()
    {
        var rows = new List<(string Method, decimal Count, decimal Total)> { ("cash", 3, 263), ("card", 1, 85), ("qr", 2, 40), ("transfer", 1, 10), ("mbank", 1, 5) };

        var merged = PaymentMethodRows.MergeCardQrTransfer(rows);

        merged.Should().Equal(("cash", 3m, 263m), ("transfer", 4m, 135m), ("mbank", 1m, 5m));
        merged.Sum(m => m.Total).Should().Be(rows.Sum(m => m.Total));
        PaymentMethodRows.MergeCardQrTransfer(new List<(string, decimal, decimal)> { ("cash", 1, 1), ("card", 1, 2) }).Should().HaveCount(2, "одна строка безнала — без изменений");
    }

    [Theory]
    [InlineData("card")]
    [InlineData("qr")]
    [InlineData("transfer")]
    [InlineData("optima")]
    public void Refund_ForNonCashMethods_GoesBackAsNonCash_NotCash(string method)
    {
        var (cash, nonCash, debtReduced, splitKnown, _, _, _) = RefundSplit.Compute(null, method, 100m, null);

        cash.Should().Be(0m);
        nonCash.Should().Be(100m, $"возврат по чеку «{method}» — безнал");
        debtReduced.Should().Be(0m);
        splitKnown.Should().BeTrue();
    }

    [Theory]
    [InlineData("qr")]
    [InlineData("card")]
    [InlineData("transfer")]
    public void OfflineQueueSale_WithCardOrQr_IsNonCash_ForRefundsAndShiftTotals(string method)
    {
        var cart = CartJson([("Хлеб", 2, 50, 0)]);
        var entry = new OfflineSaleEntry { PaymentMethod = method, CartJson = cart, ShiftId = "off", CashReceived = "0" };

        var snap = OfflineRefundPlanner.FromQueueEntry(entry)!;
        snap.PaidCash.Should().Be(0m);
        snap.PaidNonCash.Should().Be(100m);

        var local = LocalShiftTotals.Aggregate("off", [entry], [])!;
        local.CashSales.Should().Be(0m, "безнал не становится наличными");
        local.NonCashSales.Should().Be(100m);
    }

    [Theory]
    [InlineData("card")]
    [InlineData("qr")]
    [InlineData("transfer")]
    [InlineData("mbank")]
    [InlineData("optima")]
    [InlineData("obank")]
    [InlineData("bakai")]
    public void ReceiptLine_ForNonCashMethods_SaysNonCash(string method) =>
        CartReceiptTextBuilder.FormatPaymentMethodLine(method).Should().Be("Способ оплаты: Безналичными");

    [Fact]
    public void ReceiptLine_Cash_StaysCash() =>
        CartReceiptTextBuilder.FormatPaymentMethodLine("cash").Should().Be("Способ оплаты: Наличными");

    [Theory]
    [InlineData("card")]
    [InlineData("qr")]
    [InlineData("transfer")]
    public void SalesList_CardQrTransfer_AreNotCash(string method) =>
        SaleListFilter.PaymentOf(method).Should().NotBe(SaleListFilter.PaymentKind.Cash).And.NotBe(SaleListFilter.PaymentKind.All);

    [Fact]
    public void ChartColor_CardQrTransfer_OneKey()
    {
        ChartPalette.PaymentKey("card").Should().Be("cashless");
        ChartPalette.PaymentKey("qr").Should().Be("cashless");
        ChartPalette.PaymentKey("transfer").Should().Be("cashless");
    }

    [Fact]
    public void Checkout_StillSendsAnyNonCashAsTransfer_NotCardOrQr()
    {
        // Поправка владельца: касса шлёт безнал как раньше (transfer), «card» и «qr» отдельными способами не вводятся.
        var cart = CartJson([("Хлеб", 1, 100, 0)]);
        var body = QuickCheckoutBody.TryBuild(cart, "transfer", "0", null, null, Guid.NewGuid().ToString(), null, false, null, false, out _)!;
        body["payment"]!["method"]!.ToString().Should().Be("transfer");
    }
}

/// <summary>2026-11-29 (ответ Умара): баллы при возврате считает сервер. Касса: (1) не шлёт своё «снятие / возврат баллов» (двойное движение); (2) разбирает необязательное поле
/// bonus_return_preview чека и показывает «≈»-подсказку (сумма возврата × *_per_som).</summary>
[Collection("UserPreferences")]
public sealed class BonusReturnPreviewTests : IDisposable
{
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;

    public BonusReturnPreviewTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _oldLanguage;

    private static JsonElement Sale(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private const string WithPreview = """
        {"id":"s1","total":"1000.00","bonus_return_preview":{"bonus_return_left":"30.00","bonus_revert_left":"10.00","bonus_return_per_som":"0.03","bonus_revert_per_som":"0.01"}}
        """;

    [Fact]
    public void Parse_ReadsAllFourNumbers_StringsOrNumbers()
    {
        var p = BonusReturnPreview.TryParse(Sale(WithPreview))!;
        p.ReturnLeft.Should().Be(30m);
        p.RevertLeft.Should().Be(10m);
        p.ReturnPerSom.Should().Be(0.03m);
        p.RevertPerSom.Should().Be(0.01m);

        var numeric = BonusReturnPreview.TryParse(Sale("""{"bonus_return_preview":{"bonus_return_left":12.5,"bonus_revert_left":0,"bonus_return_per_som":0.05,"bonus_revert_per_som":0}}"""))!;
        numeric.ReturnLeft.Should().Be(12.5m);
        numeric.ReturnPerSom.Should().Be(0.05m);
    }

    [Theory]
    [InlineData("""{"id":"s1","total":"100"}""")]
    [InlineData("""{"id":"s1","bonus_return_preview":null}""")]
    [InlineData("""{"id":"s1","bonus_return_preview":"x"}""")]
    [InlineData("""{"id":"s1","bonus_return_preview":{}}""")]
    [InlineData("""[]""")]
    public void Parse_NoField_NoPreview(string json) => BonusReturnPreview.TryParse(Sale(json)).Should().BeNull("поле необязательное: нет его — нет подсказки");

    [Fact]
    public void ForAmount_MultipliesAmountByPerSom_CappedByLeft()
    {
        var p = BonusReturnPreview.TryParse(Sale(WithPreview))!;

        p.ForAmount(500m).Should().Be((15m, 5m), "500 сом × 0,03 и × 0,01");
        p.ForAmount(1000m).Should().Be((30m, 10m), "весь остаток чека — ровно «left»");
        p.ForAmount(5000m).Should().Be((30m, 10m), "не больше «left» (остатка чека)");
        p.ForAmount(0m).Should().Be((0m, 0m));
        p.ForAmount(333.33m).Give.Should().Be(10m, "10,0 округляется до сотых");
    }

    [Fact]
    public void Hint_Russian_BothParts_ApproxSign()
    {
        BonusReturnPreview.HintText((15m, 5m)).Should().Be("Вернётся клиенту: ≈ 15 баллов; снимется начисленных: ≈ 5");
        BonusReturnPreview.HintText((7.5m, 0m)).Should().Be("Вернётся клиенту: ≈ 7,5 баллов");
        BonusReturnPreview.HintText((0m, 2m)).Should().Be("Снимется начисленных: ≈ 2");
        BonusReturnPreview.HintText((0m, 0m)).Should().BeNull("обе части нулевые — подсказки нет");
        BonusReturnPreview.HintText((0.004m, 0.003m)).Should().BeNull();
    }

    [Fact]
    public void Hint_InAllFiveLanguages_IsTranslated()
    {
        var russian = BonusReturnPreview.HintText((15m, 5m))!;
        foreach (var lang in new[] { AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UserPreferences.Instance.Language = lang;
            var other = BonusReturnPreview.HintText((15m, 5m))!;
            other.Should().NotBe(russian, $"подсказка переведена ({lang})").And.Contain("≈").And.Contain("15").And.Contain("5");
        }
    }

    [Fact]
    public void Hint_ThroughParseAndAmount_AfterEditingTheAmount()
    {
        var p = BonusReturnPreview.TryParse(Sale(WithPreview))!;
        BonusReturnPreview.HintText(p.ForAmount(1000m)).Should().Be("Вернётся клиенту: ≈ 30 баллов; снимется начисленных: ≈ 10");
        BonusReturnPreview.HintText(p.ForAmount(200m)).Should().Be("Вернётся клиенту: ≈ 6 баллов; снимется начисленных: ≈ 2", "после правки суммы пересчитывается");
    }
}

/// <summary>Касса не двигает баллы при возврате сама: единственное место, где раньше уходила серверная операция «Возврат чека» (ClientLoyaltyStore.ReverseRemainingForSale, его зовут все
/// пути возврата: окно возврата, «ответ не дошёл», досылка офлайн-возврата), теперь только пишет локальный запасной баланс.</summary>
[Collection("LoyaltyQueue")]
public sealed class NoOwnLoyaltyOnReturnTests : IDisposable
{
    private readonly FakeNurCrmServer _server = new();
    private readonly Func<NurMarketApiClient?>? _oldProvider = ServerLoyalty.ApiProvider;

    public NoOwnLoyaltyOnReturnTests() => ClearQueueFiles();

    public void Dispose()
    {
        ServerLoyalty.ApiProvider = _oldProvider;
        _server.Dispose();
        ClearQueueFiles();
    }

    private static string QueuePath => Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "loyalty-queue.json");

    private static void ClearQueueFiles()
    {
        foreach (var p in new[] { QueuePath, QueuePath + ".bak" })
        {
            try { if (File.Exists(p)) File.Delete(p); }
            catch (IOException) { }
        }
    }

    private async Task LoginAsync()
    {
        _server.StubLogin();
        var api = new NurMarketApiClient(new AppSettings { ApiBaseUrl = _server.Url });
        await api.LoginAsync("owner@test.kg", "12345678");
        ServerLoyalty.ApiProvider = () => api;
    }

    private static int QueuedFor(string clientId)
    {
        if (!File.Exists(QueuePath))
            return 0;
        using var doc = JsonDocument.Parse(File.ReadAllText(QueuePath));
        return doc.RootElement.EnumerateArray().Count(e => e.GetProperty("ClientId").GetString() == clientId);
    }

    private IEnumerable<WireMock.Logging.ILogEntry> BonusHits(string clientId) =>
        _server.Server.LogEntries.Where(e => e.RequestMessage.Method == "POST" && e.RequestMessage.Path == $"/api/main/clients/{clientId}/bonus/");

    [Theory]
    [InlineData(40.0)]   // начислено за чек — раньше уходило «снять 40»
    [InlineData(-30.0)]  // списано на оплату — раньше уходило «вернуть 30»
    public async Task FullReturn_DoesNotSendOwnBonusMovement_ToServer(double delta)
    {
        await LoginAsync();
        var client = "ret-" + Guid.NewGuid().ToString("N");
        var sale = "sale-" + Guid.NewGuid().ToString("N");
        _server.Json("POST", $"/api/main/clients/{client}/bonus/", 200, "{\"bonus_balance\":\"0.00\"}");
        ClientLoyaltyStore.AdjustBalance(client, Math.Abs(delta) + 100);
        ClientLoyaltyStore.RecordTransaction(sale, client, delta);

        ClientLoyaltyStore.ReverseRemainingForSale(sale);
        await Task.Delay(400); // раньше операция уходила в фоне

        BonusHits(client).Should().BeEmpty("баллы при возврате двигает сервер (ret_redeem / ret_earn) — своя операция была бы двойным движением");
        QueuedFor(client).Should().Be(0, "и в очередь бонусов ничего не встаёт");
        ClientLoyaltyStore.RemainingForSale(sale).Should().Be(0, "локальная запись о продаже закрыта (запасной баланс без связи)");
    }
}

/// <summary>2026-11-29 (ответ Умара: сервер принимает attributes [{key,value,unit?}] в create-manual / products/ / PATCH и отдаёт в products/list; storage_location — строка на филиал):
/// касса уже шлёт attributes по правилам сервера (ключ — латиница с буквы до 32, значение — строка до 64 или число, не больше 30 штук; лишнее обрезается/отбрасывается, сохранение не ломается)
/// и ячейку storage_location. Филиал идёт в адресе запроса (?branch=, как у всех запросов кассы).</summary>
public sealed class AttributesAndLocationLimitsTests
{
    [Fact]
    public void ProductBody_Attributes_AreCutToServerLimits_StorageLocationIsSent()
    {
        var attrs = Enumerable.Range(0, 40).Select(i => new NurMarketKassa.Models.Pos.AutoPartAttr { Key = "k" + i, Value = new string('v', 100) }).ToList();
        attrs.Add(new NurMarketKassa.Models.Pos.AutoPartAttr { Key = "1bad", Value = "x" });
        attrs.Add(new NurMarketKassa.Models.Pos.AutoPartAttr { Key = new string('a', 40), Value = "x" });
        var request = new NurMarketKassa.Services.Api.ProductEditRequest
        {
            Name = "Фильтр", Unit = "шт", Quantity = 1, Price = 100,
            Attributes = attrs, SendStorageLocation = true, StorageLocation = " B-2 ",
        };

        var body = NurMarketKassa.Services.Api.CatalogApiService.BuildProductBody(request);

        var list = ((object[])body["attributes"]!).Cast<Dictionary<string, object?>>().ToList();
        list.Should().HaveCount(30, "не больше 30 атрибутов");
        list.Should().OnlyContain(a => ((string)a["key"]!).Length <= 32 && char.IsLetter(((string)a["key"]!)[0]), "ключ — с буквы, до 32 знаков");
        list.Should().OnlyContain(a => ((string)a["value"]!).Length <= 64, "значение — до 64 знаков");
        body["storage_location"].Should().Be("B-2", "ячейка уходит строкой без пробелов по краям");
    }
}
