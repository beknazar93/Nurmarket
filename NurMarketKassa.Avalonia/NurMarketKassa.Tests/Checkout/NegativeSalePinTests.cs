using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-25 (ответ бэкенда #0019a, настройка магазина negative_sale_pin): кассиру продажа в минус только по PIN владельца/админа —
/// без тихого автоповтора, без фона при возможной нехватке, отказ с pin_required ведёт к окну PIN. Настройка выключена или вошёл владелец — всё как раньше.</summary>
[Collection("ServerFeatures")]
public sealed class NegativeSalePinTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-salepin-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;
    private readonly bool _oldSell = UserPreferences.Instance.SellWithoutStock;
    private readonly Func<JsonElement>? _user = EmployeeAccessGate.CurrentUserProvider;
    private readonly Func<string, CatalogProductTileVm?> _lookup = NegativeStockPolicy.TileLookup;
    private readonly Func<DateTime?> _synced = NegativeStockPolicy.LocalStockSyncedUtc;
    private readonly Func<string, bool> _carcass = NegativeStockPolicy.IsCarcassProduct;

    public NegativeSalePinTests()
    {
        UserPreferences.Instance.Language = AppLanguage.Russian;
        UserPreferences.Instance.SellWithoutStock = true; // по умолчанию у магазинов включено
        ServerCapabilities.DirOverride = _dir;
        ServerCapabilities.SetFeaturesForTests();
        ServerCapabilities.Reset();
        DeviceIdentity.DirOverride = _dir;
        DeviceIdentity.ResetForTests();
        ServerStock.SetPoliciesForTests(null);
        NegativeStockPolicy.LocalStockSyncedUtc = () => DateTime.UtcNow.AddMinutes(-1);
        NegativeStockPolicy.IsCarcassProduct = _ => false;
        Role("cashier");
    }

    public void Dispose()
    {
        UserPreferences.Instance.Language = _oldLanguage;
        UserPreferences.Instance.SellWithoutStock = _oldSell;
        EmployeeAccessGate.CurrentUserProvider = _user;
        NegativeStockPolicy.TileLookup = _lookup;
        NegativeStockPolicy.LocalStockSyncedUtc = _synced;
        NegativeStockPolicy.IsCarcassProduct = _carcass;
        ServerStock.SetPoliciesForTests(null);
        ServerCapabilities.DirOverride = null;
        ServerCapabilities.SetFeaturesForTests();
        DeviceIdentity.DirOverride = null;
        DeviceIdentity.ResetForTests();
        PosApp.ActiveShiftId = null;
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static void Role(string role)
    {
        var payload = JsonDocument.Parse($$"""{"id":"u1","role":"{{role}}"}""").RootElement.Clone();
        EmployeeAccessGate.CurrentUserProvider = () => payload;
    }

    private static void SalePin(bool on) => ServerStock.SetPoliciesForTests(new StockPolicies("fifo", false, StockPolicies.Allow, StockPolicies.Warn, NegativeSalePin: on));

    private static ApiException Refusal(string json) => new("Отказ", 400, JsonDocument.Parse(json).RootElement.Clone());

    private static ApiException Shortage() => Refusal(
        """{"code":"insufficient_stock","errors":[{"code":"insufficient_stock","product_name":"Сахар","available":"1","requested":"3"}]}""");

    private static ApiException ShortagePin() => Refusal(
        """{"code":"insufficient_stock","pin_required":true,"errors":[{"code":"insufficient_stock","product_name":"Сахар","available":"1","requested":"3"}]}""");

    private const string SugarId = "5a5a5a5a-0000-4000-8000-000000000025";

    private static string CartJson(double qty = 3) => new JsonObject
    {
        ["items"] = new JsonArray(new JsonObject { ["product_id"] = SugarId, ["product_name"] = "Сахар", ["quantity"] = qty, ["unit_price"] = 10.0 }),
    }.ToJsonString();

    private static JsonObject Body(double qty) => QuickCheckoutBody.TryBuild(CartJson(qty), "cash", "30", null, null, Guid.NewGuid().ToString(), null, false, null, false, out _)!;

    private void Stock(double quantity) =>
        NegativeStockPolicy.TileLookup = id => id == SugarId ? new CatalogProductTileVm(SugarId, "Сахар", "10.00 сом", false) { Unit = "шт", Quantity = quantity } : null;

    private static (PosCheckoutService Svc, InsufficientStockOwnerPinTests.ApiProxy Api) Service(Func<int, Exception> refuse)
    {
        PosApp.ActiveShiftId = Guid.NewGuid().ToString();
        var api = DispatchProxy.Create<InsufficientStockOwnerPinTests.ITestSalesApi, InsufficientStockOwnerPinTests.ApiProxy>();
        ((InsufficientStockOwnerPinTests.ApiProxy)(object)api).Refuse = refuse;
        return (new PosCheckoutService(MakeCart(CartJson()), api, null!, null!, null!, null!, Null<IAutonomousAuthService>()), (InsufficientStockOwnerPinTests.ApiProxy)(object)api);
    }

    private static async Task<PosCheckoutResult?> PayAsync(PosCheckoutService svc, PosCheckoutRequest request)
    {
        var m = typeof(PosCheckoutService).GetMethod("TryQuickCheckoutAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var task = (Task)m.Invoke(svc, [request, CancellationToken.None, CancellationToken.None, TimeSpan.FromSeconds(30)])!;
        await task;
        return (PosCheckoutResult?)task.GetType().GetProperty("Result")!.GetValue(task);
    }

    private static PosCheckoutRequest Cash(bool background = false) =>
        new() { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30, BackgroundSend = background };

    private static string? Blocker(PosCheckoutService svc, JsonObject body) =>
        (string?)typeof(PosCheckoutService).GetMethod("BackgroundBlocker", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(svc, [Cash(background: true), CartJson(), 30.0, Guid.NewGuid().ToString("N"), body]);

    [Fact]
    public void Settings_ReadsTheFlag_MissingIsOff()
    {
        ServerStock.ParsePolicies(JsonDocument.Parse("""{"costing_method":"fifo","negative_sale_pin":true}""").RootElement)!.NegativeSalePin.Should().BeTrue();
        ServerStock.ParsePolicies(JsonDocument.Parse("""{"costing_method":"fifo","negative_sale_pin":false}""").RootElement)!.NegativeSalePin.Should().BeFalse();
        ServerStock.ParsePolicies(JsonDocument.Parse("""{"costing_method":"fifo"}""").RootElement)!.NegativeSalePin.Should().BeFalse("старый сервер — как раньше");

        ServerStock.NegativeSalePinKnownOn.Should().BeFalse("настройки не прочитаны — как раньше");
        SalePin(true);
        ServerStock.NegativeSalePinKnownOn.Should().BeTrue();
    }

    [Fact]
    public void FlagOff_EverythingAsBefore()
    {
        SalePin(false);
        NegativeStockPolicy.EnabledWithoutPin.Should().BeTrue();
        CheckoutRetryPolicy.Decide(PosCheckoutResult.InsufficientStockFailure("нет", null), false).Should().Be(CheckoutRetryAction.AutoRetryIntoMinus);

        ServerStock.SetPoliciesForTests(null);
        NegativeStockPolicy.EnabledWithoutPin.Should().BeTrue("настройки не прочитаны — как раньше");
        CheckoutRetryPolicy.Decide(PosCheckoutResult.InsufficientStockFailure("нет", null), false).Should().Be(CheckoutRetryAction.AutoRetryIntoMinus);

        UserPreferences.Instance.SellWithoutStock = false;
        SalePin(true);
        NegativeStockPolicy.EnabledWithoutPin.Should().BeFalse("настройка кассы выключена — как было");
        CheckoutRetryPolicy.Decide(PosCheckoutResult.InsufficientStockFailure("нет", null), false).Should().Be(CheckoutRetryAction.AskSaleIntoMinus);
    }

    [Fact]
    public void FlagOn_Cashier_NoSilentAutoRetry_OwnerUnchanged()
    {
        SalePin(true);
        NegativeStockPolicy.CashierNeedsPin.Should().BeTrue();
        NegativeStockPolicy.CanAdd(0, 1, false).Should().BeTrue("добавление в чек не меняется — PIN спрашивается при оплате");
        CheckoutRetryPolicy.Decide(PosCheckoutResult.InsufficientStockFailure("нет", null), false).Should().Be(CheckoutRetryAction.AskSaleIntoMinus, "сразу «Продать по PIN владельца»");

        foreach (var role in new[] { "owner", "admin" })
        {
            Role(role);
            NegativeStockPolicy.CashierNeedsPin.Should().BeFalse(role + " PIN не нужен");
            CheckoutRetryPolicy.Decide(PosCheckoutResult.InsufficientStockFailure("нет", null), false).Should().Be(CheckoutRetryAction.AutoRetryIntoMinus, role + ": как раньше");
        }
    }

    [Fact]
    public void AfterAutoRetry_PinRequired_AsksOnce()
    {
        CheckoutRetryPolicy.AfterAutoRetry(PosCheckoutResult.InsufficientStockFailure("нет", null, pinRequired: true)).Should().Be(CheckoutRetryAction.AskSaleIntoMinus);
        CheckoutRetryPolicy.AfterAutoRetry(PosCheckoutResult.InsufficientStockFailure("нет", null)).Should().Be(CheckoutRetryAction.None);
        CheckoutRetryPolicy.AfterAutoRetry(PosCheckoutResult.Failed("другое")).Should().Be(CheckoutRetryAction.None);
        // после вопроса PIN повторов больше нет: флаг уже стоит
        CheckoutRetryPolicy.Decide(PosCheckoutResult.InsufficientStockFailure("нет", null, pinRequired: true), allowNegativeAlreadySent: true).Should().Be(CheckoutRetryAction.None);
    }

    [Fact]
    public void ErrorCode_PinRequiredInsideInsufficientStock()
    {
        ServerErrorCodes.IsStockPinRequired(ShortagePin()).Should().BeTrue();
        ServerErrorCodes.IsStockPinRequired(Refusal("""{"code":"insufficient_stock","detail":{"pin_required":true}}""")).Should().BeTrue();
        ServerErrorCodes.IsStockPinRequired(Shortage()).Should().BeFalse();
        ServerErrorCodes.IsStockPinRequired(Refusal("""{"code":"duplicate_line","pin_required":true}""")).Should().BeFalse();
        ServerErrorCodes.IsStockPinRequired(new ApiException("x", 403, JsonDocument.Parse("""{"code":"pin_required"}""").RootElement.Clone())).Should().BeFalse("403 — другой путь");
    }

    [Fact]
    public async Task FlagAlreadySent_PinRequired_ReturnsPinPath_SameKey()
    {
        var (svc, api) = Service(_ => ShortagePin());
        var request = Cash();
        request.AllowNegativeStock = true; // автоповтор «Продавать без остатка» без PIN

        var result = await PayAsync(svc, request);
        result.Should().NotBeNull();
        result!.InsufficientStock.Should().BeTrue("не общий текст ошибки, а окно PIN");
        result.StockPinRequired.Should().BeTrue();
        api.Bodies.Should().ContainSingle("однозначный отказ — без повторов");

        var again = await PayAsync(svc, request); // повтор после PIN — тем же ключом
        api.Keys.Should().HaveCount(2);
        api.Keys[1].Should().Be(api.Keys[0], "отказ ключ не занял");
        again!.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task FlagAlreadySent_PlainShortage_AsBefore()
    {
        var (svc, _) = Service(_ => Shortage());
        var request = Cash();
        request.AllowNegativeStock = true;
        var result = await PayAsync(svc, request);
        (result?.InsufficientStock ?? false).Should().BeFalse("без pin_required — как раньше, повторов нет");
    }

    [Fact]
    public void Background_FlagOnCashier_ShortStockWaitsForServer_OwnerAndFlagOffAsBefore()
    {
        var (svc, _) = Service(_ => Shortage());
        Stock(2);

        SalePin(false);
        (Blocker(svc, Body(3)) ?? "").Should().NotContain("остаток проверяет сервер", "настройка выключена — фон как раньше");

        SalePin(true);
        Blocker(svc, Body(3)).Should().Contain("PIN", "кассир: при возможной нехватке чек ждёт сервер — иначе досылка offline:true прошла бы без PIN");
        Stock(100);
        (Blocker(svc, Body(3)) ?? "").Should().NotContain("остаток проверяет сервер", "остатка точно хватает — фон как обычно");

        Stock(2);
        Role("owner");
        (Blocker(svc, Body(3)) ?? "").Should().NotContain("остаток проверяет сервер", "владельцу PIN не нужен — как раньше");
    }
}
