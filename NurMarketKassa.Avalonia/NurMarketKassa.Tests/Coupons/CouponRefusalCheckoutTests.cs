using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using MediatR;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Infrastructure;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Coupons;

/// <summary>2026-12-10 (аудит 10.12, дыра 1): сервер отказал по купону при оплате (погашен на другой кассе, истёк, чужой клиент) — касса НЕ ведёт чек «старым путём» со скидкой купона как с ручной:
/// продажа не проводится, результат помечен CouponRejected (окно кассы снимает купон), причина — на понятном языке. То же, если быстрый путь чек не берёт (офлайн-смена).</summary>
[Collection("Wave5Database")] // та же коллекция, что у CouponCheckoutTests: общие статические настройки (язык, смена) не меняются параллельно
public sealed class CouponRefusalCheckoutTests : IDisposable
{
    public interface ITestSalesApi : ISalesApiService, IPosQuickCheckoutApi { }

    public class ApiProxy : DispatchProxy
    {
        public readonly List<JsonObject> Bodies = new();
        public Func<ApiException>? Refuse;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "PosQuickCheckoutAsync" && args is { Length: >= 2 })
            {
                Bodies.Add((JsonObject)JsonNode.Parse(((JsonObject)args[0]!).ToJsonString())!);
                return Task.FromException<JsonElement>(Refuse!());
            }
            throw new NotSupportedException(targetMethod?.Name);
        }
    }

    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;
    private readonly string? _savedShift = PosApp.ActiveShiftId;

    public CouponRefusalCheckoutTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose()
    {
        UserPreferences.Instance.Language = _oldLanguage;
        PosApp.ActiveShiftId = _savedShift;
    }

    private static string Cart(bool withPromo)
    {
        var root = (JsonObject)JsonNode.Parse(CartJson([("Товар-" + Guid.NewGuid().ToString("N")[..6], 2, 100, 0)], 10))!; // скидка 10 % — как её поставил купон
        if (withPromo)
            root["promo_code"] = "NMC7K2M9XQ4HA";
        return root.ToJsonString();
    }

    private static async Task<(PosCheckoutResult? Result, ApiProxy Api)> QuickAsync(Func<ApiException> refuse, string cartJson, bool background = false, double expected = 180)
    {
        PosApp.ActiveShiftId = Guid.NewGuid().ToString();
        var cart = MakeCart(cartJson);
        var api = DispatchProxy.Create<ITestSalesApi, ApiProxy>();
        ((ApiProxy)(object)api).Refuse = refuse;
        var svc = new PosCheckoutService(cart, api, Null<IShiftApiService>(), Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
        var request = new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "180", PrintReceipt = false, ExpectedTotal = expected, BackgroundSend = background };
        var m = typeof(PosCheckoutService).GetMethod("TryQuickCheckoutAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var task = (Task)m.Invoke(svc, new object[] { request, CancellationToken.None, CancellationToken.None, TimeSpan.FromSeconds(30) })!;
        await task;
        return ((PosCheckoutResult?)task.GetType().GetProperty("Result")!.GetValue(task), (ApiProxy)(object)api);
    }

    private static ApiException Refusal(int status, string body) => new("srv", status, JsonDocument.Parse(body).RootElement.Clone());

    [Theory]
    [InlineData(400, """{"code":"coupon_used"}""", "использованы")]
    [InlineData(409, """{"code":"coupon_expired"}""", "истёк")]
    [InlineData(409, """{"code":"coupon_wrong_client"}""", "другого клиента")]
    [InlineData(404, """{"code":"coupon_not_found"}""", "не найден")]
    [InlineData(400, """{"promo_code":["Купон недействителен"]}""", "не принят")]
    public async Task CouponRefusal4xx_WithPromoCodeInReceipt_StopsTheSale_AndDoesNotFallBackToOldPath(int status, string body, string reasonWord)
    {
        var (result, api) = await QuickAsync(() => Refusal(status, body), Cart(withPromo: true));

        result.Should().NotBeNull("null отправил бы чек старым путём со скидкой купона как с ручной — купон гасился бы бесконечно");
        result!.IsSuccess.Should().BeFalse();
        result.CouponRejected.Should().BeTrue("окно кассы по этому признаку снимает купон из чека");
        result.ErrorMessage.Should().Contain("купон снят").And.Contain(reasonWord);
        api.Bodies.Should().ContainSingle("повторов нет: отказ по существу");
        api.Bodies[0]["promo_code"]!.ToString().Should().Be("NMC7K2M9XQ4HA");
    }

    [Fact]
    public async Task CouponRefusal_BackgroundSendRequested_StillAsksServerBeforeTakingMoney()
    {
        var (result, api) = await QuickAsync(() => Refusal(400, """{"code":"coupon_used"}"""), Cart(withPromo: true), background: true);

        api.Bodies.Should().ContainSingle("с купоном чек в фон не уходит: ответ сервера нужен до приёма денег");
        result!.CouponRejected.Should().BeTrue();
        result.SavedOffline.Should().BeFalse();
    }

    [Fact]
    public async Task NonCouponRefusal_WithPromoCode_StopsTheSale_ButKeepsTheCoupon()
    {
        var (result, _) = await QuickAsync(() => Refusal(400, """{"code":"shift_closed"}"""), Cart(withPromo: true));

        result.Should().NotBeNull("старый путь потерял бы promo_code");
        result!.IsSuccess.Should().BeFalse();
        result.CouponRejected.Should().BeFalse("причина не в купоне — купон не снимаем");
    }

    [Fact]
    public async Task Refusal_WithoutPromoCode_StillGoesToOldPath_AsBefore()
    {
        var (result, _) = await QuickAsync(() => Refusal(400, """{"code":"coupon_used"}"""), Cart(withPromo: false));

        result.Should().BeNull("без купона в чеке поведение прежнее: отказ по существу — старый путь");
    }

    [Fact]
    public async Task OfflineShift_WithServerCouponInReceipt_SaleIsNotProcessedAsManualDiscount()
    {
        using var fake = new FakeNurCrmServer();
        fake.StubLogin();
        var api = await LoggedInAsync(fake);
        PosApp.ActiveShiftId = "offline-shift-" + Guid.NewGuid().ToString("N")[..8]; // быстрый путь такую смену не берёт
        PosApp.AuthApi ??= Null<IAuthApiService>();
        var service = new PosCheckoutService(MakeCart(Cart(withPromo: true)), new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());

        var result = await service.CheckoutAsync(new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "180", PrintReceipt = false, ExpectedTotal = 180 });

        result.IsSuccess.Should().BeFalse("раньше такой чек уходил старым путём со скидкой купона как с ручной");
        result.CouponRejected.Should().BeTrue();
        result.ErrorMessage.Should().Contain("купон снят").And.Contain("сервер");
        Requests(fake, "POST", "/sales").Should().BeEmpty("старый путь (sales/…) не запускался");
        Requests(fake, "POST", "/pos/checkout").Should().BeEmpty();
    }

    /// <summary>2026-12-11 (аудит 11.12, блокер 6): без признака pos_quote итог чека с купоном сверяется кассой: итог тела со скидкой купона ≠ итог окна оплаты — продажа не уходит.</summary>
    [Fact]
    public async Task CouponReceipt_LocalTotalDiffersFromPaymentWindow_SaleIsNotSent()
    {
        var (result, api) = await QuickAsync(() => Refusal(400, """{"code":"never"}"""), Cart(withPromo: true), expected: 170);

        api.Bodies.Should().BeEmpty("итог с купоном 180 ≠ 170 в окне оплаты — на сервер не отправляем");
        result.Should().NotBeNull();
        result!.CouponRejected.Should().BeTrue();
        result.ErrorMessage.Should().Contain("не совпал").And.Contain("180").And.Contain("170");
    }

    [Fact]
    public async Task CouponReceipt_LocalTotalMatches_GoesToServer()
    {
        var (_, api) = await QuickAsync(() => Refusal(400, """{"code":"coupon_used"}"""), Cart(withPromo: true), expected: 180);
        api.Bodies.Should().ContainSingle("итог с купоном сошёлся с окном оплаты");
    }

    [Fact]
    public void CouponReason_ReadsCouponCodeFromTheRefusal()
    {
        CouponsApi.CouponReason(Refusal(409, """{"code":"coupon_expired"}""")).Should().Be("coupon_expired");
        CouponsApi.CouponReason(Refusal(409, """{"code":"price_changed"}""")).Should().BeNull();
        CouponsApi.CouponReason(Refusal(400, """{"promo_code":["x"]}""")).Should().Be("coupon_rejected");
        CouponsApi.MessageFor("coupon_used").Should().Contain("использованы", "сервер отвечает coupon_used, когда купон уже погашен на другой кассе");
    }
}
