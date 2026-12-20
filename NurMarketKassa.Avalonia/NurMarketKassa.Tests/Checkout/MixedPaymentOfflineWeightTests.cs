using System.Globalization;
using System.Text.Json.Nodes;
using FluentAssertions;
using MediatR;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Infrastructure;
using Xunit.Abstractions;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-20 (жалоба клиента: «смешанная продажа не работает в локальном режиме кассы»; владелец: весы Rongta): смешанная оплата без связи
/// с весовыми строками (этикетка Rongta «по сумме», «По сумме» в окне «Взвесить», обычный вес × цена) и обычной строкой.</summary>
[Collection("ServerFeatures")]
public sealed class MixedPaymentOfflineWeightTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly FakeNurCrmServer _fake = new();
    private readonly string _shiftId = Guid.NewGuid().ToString();
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly bool _savedBootstrap = PosApp.IsOfflineBootstrap;
    private readonly Func<bool> _savedWeighedEnabled = WeighedAmount.Enabled;
    private readonly Func<bool> _savedFloor = QuantityRules.WeightLineFloorEnabled;
    private readonly List<string> _names = new();

    public MixedPaymentOfflineWeightTests(ITestOutputHelper output)
    {
        _out = output;
        PosApp.ActiveShiftId = _shiftId;
        PosApp.AuthApi ??= Null<IAuthApiService>();
        ServerOutageMonitor.ResetForTests();
    }

    public void Dispose()
    {
        try
        {
            OfflineDatabase.RemoveIds(OfflinePendingSalesStore.LoadAll()
                .Where(e => _names.Any(n => e.CartJson.Contains(n, StringComparison.Ordinal))).Select(e => e.Id).ToList());
        }
        catch (Exception) { }
        ServerOutageMonitor.ResetForTests();
        PosApp.IsOfflineBootstrap = _savedBootstrap;
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        WeighedAmount.Enabled = _savedWeighedEnabled;
        QuantityRules.WeightLineFloorEnabled = _savedFloor;
        QuantityRules.WeightStep = QuantityRules.DefaultWeightStep;
        _fake.Dispose();
    }

    private string Tag(string prefix)
    {
        var name = prefix + "-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        return name;
    }

    private static JsonObject WeightLine(string name, double kg, double pricePerKg) => new()
    {
        ["id"] = "line-" + Guid.NewGuid().ToString("N"),
        ["product_id"] = Guid.NewGuid().ToString(),
        ["product_name"] = name,
        ["quantity"] = kg,
        ["unit_price"] = pricePerKg,
        ["is_weight"] = true,
        ["server_is_weight"] = true,
        ["product"] = new JsonObject { ["must_weigh"] = true },
    };

    private static JsonObject PieceLine(string name, double qty, double price) => new()
    {
        ["id"] = "line-" + Guid.NewGuid().ToString("N"),
        ["product_id"] = Guid.NewGuid().ToString(),
        ["product_name"] = name,
        ["quantity"] = qty,
        ["unit_price"] = price,
        ["server_is_weight"] = false,
    };

    /// <summary>Чек: этикетка Rongta «по сумме» (вес восстановлен из суммы), «По сумме» из окна «Взвесить», обычный вес × цена, штучный товар.</summary>
    private string WeighedCart(string tag)
    {
        var label = WeightLine(tag + "-label", 0.347, 289);
        label[ReceiptSnapshotCartEditor.LabelAmountField] = 100.28;
        var bySum = WeightLine(tag + "-bysum", 0.357, 420);
        bySum[WeighedAmount.Field] = 150;
        var plain = WeightLine(tag + "-plain", 1.234, 333.33);
        var piece = PieceLine(tag + "-piece", 2, 45.5);
        return new JsonObject { ["items"] = new JsonArray(label, bySum, plain, piece) }.ToJsonString();
    }

    private async Task<PosCheckoutService> ServiceAsync(string cartJson)
    {
        var api = await LoggedInAsync(_fake);
        return new PosCheckoutService(MakeCart(cartJson), new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
    }

    private static decimal TotalOf(string cartJson)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(cartJson);
        return Math.Round((decimal)CartTotalsCalculator.Calculate(doc.RootElement).TotalDue, 2);
    }

    private static PosCheckoutRequest Mixed(decimal cash, decimal card, decimal total) => new()
    {
        PaymentMethod = "mixed",
        CashReceived = cash.ToString("0.00", CultureInfo.InvariantCulture),
        NonCashReceived = card.ToString("0.00", CultureInfo.InvariantCulture),
        PrintReceipt = false,
        ExpectedTotal = (double)total,
    };

    private static decimal Dec(JsonNode? n) => decimal.Parse(n!.GetValue<string>(), CultureInfo.InvariantCulture);

    /// <summary>Наличных больше итога в смешанной оплате нет: окно оплаты требует «нал + безнал = итог» (сдачи у смешанной нет), без связи такой чек в очередь не встаёт.</summary>
    [Fact]
    public void MixedOffline_OverpaidOrShortParts_AreRefused_WithWeighedCart()
    {
        WeighedAmount.Enabled = () => true;
        QuantityRules.WeightLineFloorEnabled = () => true;
        var cart = WeighedCart(Tag("meat"));
        var total = TotalOf(cart);
        PosCheckoutService.MixedOfflineProblem(Mixed(100m, total - 100m, total), cart, (double)total).Should().BeNull("части сходятся с итогом до копейки");
        PosCheckoutService.MixedOfflineProblem(Mixed(105m, total - 100m, total), cart, (double)total).Should().NotBeNull("лишние наличные — это не смешанная разбивка");
        PosCheckoutService.MixedOfflineProblem(Mixed(100m, total - 100.02m, total), cart, (double)total).Should().NotBeNull("не хватает 2 тыйына");
    }

    /// <summary>Свойство на 3000 случайных чеках (вес × цена, этикетка «по сумме», «По сумме» из окна «Взвесить», штучные, скидки строк и чека,
    /// шаг весов 0,01 и 1 сом). Два взвешивания одного товара по одной цене чек кассы склеивает в одну строку (ReceiptSnapshotCartEditor.AddProduct) — здесь это одна строка с общим весом: смешанная без связи встаёт в очередь, а итог тела досылки (его посчитает сервер) равен итогу кассира — разбивка нал + безнал сходится и на сервере.</summary>
    [Fact]
    public void RandomWeighedCarts_MixedIsQueueable_AndReplayBodyTotalEqualsCashierTotal()
    {
        var rnd = new Random(20261220);
        var fails = new List<string>();
        for (var n = 0; n < 3000 && fails.Count < 15; n++)
        {
            var exact = rnd.Next(2) == 0;
            var floor = rnd.Next(4) != 0;
            var somStep = rnd.Next(3) == 0;
            WeighedAmount.Enabled = () => exact;
            QuantityRules.WeightLineFloorEnabled = () => floor;
            QuantityRules.WeightStep = somStep ? (() => 1m) : (Func<decimal>)QuantityRules.DefaultWeightStep;
            var items = new JsonArray();
            var count = rnd.Next(1, 5);
            for (var i = 0; i < count; i++)
            {
                var price = Math.Round(50 + rnd.NextDouble() * 900, rnd.Next(2) == 0 ? 0 : 2);
                var kind = rnd.Next(5);
                JsonObject line;
                if (kind == 4)
                    line = PieceLine("p" + i, rnd.Next(1, 4), Math.Round(10 + rnd.NextDouble() * 200, 2));
                else
                {
                    var kg = Math.Round(0.05 + rnd.NextDouble() * 2.5, 3);
                    line = WeightLine("w" + i, kg, price);
                    if (kind == 1)
                        line[ReceiptSnapshotCartEditor.LabelAmountField] = Math.Round(kg * price, 2);
                    if (kind == 2)
                    {
                        var amount = (decimal)Math.Round(20 + rnd.NextDouble() * 800, rnd.Next(2) == 0 ? 0 : 2);
                        var plan = WeighedAmount.Plan(amount, (decimal)price, exact)!;
                        line["quantity"] = (double)plan.Kg;
                        if (plan.ExactLine)
                            line[WeighedAmount.Field] = (double)amount;
                    }
                }
                if (rnd.Next(5) == 0 && line[WeighedAmount.Field] is null)
                    line["discount_total"] = Math.Round(rnd.NextDouble() * 20, 2);
                items.Add(line);
            }
            var root = new JsonObject { ["items"] = items };
            if (rnd.Next(5) == 0)
                root["order_discount_percent"] = rnd.Next(1, 15).ToString(CultureInfo.InvariantCulture);
            var cart = root.ToJsonString();
            var total = TotalOf(cart);
            if (total < 1m)
                continue;
            var cash = Math.Round(total / 3, 2);
            var req = Mixed(cash, total - cash, total);
            var problem = PosCheckoutService.MixedOfflineProblem(req, cart, (double)total);
            var body = QuickCheckoutBody.TryBuild(cart, "mixed", req.CashReceived, req.NonCashReceived, null, null, null, false, null, false, out var why);
            var bodyTotal = body is null ? -1m : Math.Round((decimal)QuickCheckoutBody.ComputeTotal(body), 2);
            if (problem != null || bodyTotal != total)
                fails.Add($"exact={exact} floor={floor} som={somStep} total={total} body={bodyTotal} problem={(problem != null)} why={why}\n   cart={cart}\n   body={body?.ToJsonString()}");
        }
        QuantityRules.WeightStep = QuantityRules.DefaultWeightStep;
        foreach (var f in fails)
            _out.WriteLine(f);
        fails.Should().BeEmpty(string.Join("\n", fails.Take(6)));
    }

    public static IEnumerable<object[]> Modes()
    {
        foreach (var localBootstrap in new[] { true, false })
        foreach (var exactLine in new[] { true, false })
        foreach (var floor in new[] { true, false })
            yield return new object[] { localBootstrap, exactLine, floor };
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task MixedOffline_WithWeighedLines_IsQueued_AndReplayKeepsBothPartsEqualToTotal(bool localBootstrap, bool exactLine, bool floor)
    {
        WeighedAmount.Enabled = () => exactLine;
        QuantityRules.WeightLineFloorEnabled = () => floor;
        var tag = Tag("meat");
        var cart = WeighedCart(tag);
        var total = TotalOf(cart);
        if (!floor) // 2026-12-20: при округлении весовых строк вниз итог может быть целым — копейки проверяем только без округления
            total.Should().NotBe(Math.Round(total, 0), "итог с копейками — проверяем именно копейки весовых строк");
        var service = await ServiceAsync(cart);
        if (localBootstrap)
            PosApp.IsOfflineBootstrap = true; // «локальный режим» — касса запущена без сервера
        else
            ServerOutageMonitor.ReportFailure("тест", "нет связи", hard: true); // авария сервера

        var cash = 100m;
        var card = total - cash;
        var result = await service.CheckoutAsync(Mixed(cash, card, total));
        _out.WriteLine($"local={localBootstrap} exact={exactLine} floor={floor} total={total} → ok={result.IsSuccess} offline={result.SavedOffline} err={result.ErrorMessage}");

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.SavedOffline.Should().BeTrue();
        Requests(_fake, "POST", "/api/main/pos/checkout/").Should().BeEmpty("без связи касса на сервер не ходит");

        var entry = OfflinePendingSalesStore.LoadAll().Single(e => e.CartJson.Contains(tag, StringComparison.Ordinal));
        entry.PaymentMethod.Should().Be("mixed");
        decimal.Parse(entry.CashReceived!, CultureInfo.InvariantCulture).Should().Be(cash);
        decimal.Parse(entry.NonCashReceived!, CultureInfo.InvariantCulture).Should().Be(card);
        entry.QuickCheckoutAttempted.Should().BeTrue();

        // Досылка: обе части на месте, по одному разу, и вместе ровно итог тела, который посчитает сервер.
        var body = SyncService.BuildQuickReplayBody(entry);
        body.Should().NotBeNull("смешанная досылается только быстрым путём");
        var payment = body!["payment"]!;
        payment["method"]!.GetValue<string>().Should().Be("mixed");
        Dec(payment["cash_amount"]).Should().Be(cash);
        Dec(payment["card_amount"]).Should().Be(card);
        var serverTotal = Math.Round((decimal)QuickCheckoutBody.ComputeTotal(body), 2);
        _out.WriteLine($"   body total={serverTotal}, body={body.ToJsonString()}");
        (Dec(payment["cash_amount"]) + Dec(payment["card_amount"])).Should().Be(serverTotal, "сервер сверяет разбивку с итогом продажи");

        // Наличные смены — только наличная часть.
        var totals = LocalShiftTotals.Aggregate(_shiftId, [entry], [])!;
        totals.CashSales.Should().Be(cash);
        totals.NonCashSales.Should().Be(card);
    }
}
