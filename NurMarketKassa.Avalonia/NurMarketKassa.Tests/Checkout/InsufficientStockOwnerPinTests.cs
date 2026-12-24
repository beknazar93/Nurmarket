using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-23 (решение владельца): 400 insufficient_stock на оплате — продажа не создана, касса возвращает признак (окно предложит «Продать по PIN владельца»),
/// повтор уходит с allow_negative_stock: true и НОВЫМ ключом; повтор после неясного исхода сюда не попадает (ветка keyMaybeSentBefore / attempt > 1 в сервисе).</summary>
[Collection("ServerFeatures")]
public sealed class InsufficientStockOwnerPinTests : IDisposable
{
    public interface ITestSalesApi : ISalesApiService, IPosQuickCheckoutApi { }

    public class ApiProxy : DispatchProxy
    {
        public readonly List<JsonObject> Bodies = new();
        public readonly List<string?> Keys = new();
        public Func<int, Exception>? Refuse;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "PosQuickCheckoutAsync" && args is { Length: >= 2 })
            {
                Bodies.Add((JsonObject)JsonNode.Parse(((JsonObject)args[0]!).ToJsonString())!);
                Keys.Add(args[1] as string);
                return Task.FromException<JsonElement>(Refuse!(Bodies.Count));
            }
            throw new NotSupportedException(targetMethod?.Name);
        }
    }

    public class CartProxy : DispatchProxy
    {
        public string Json = "{}";
        private JsonElement _root;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "get_HasCart": return true;
                case "get_LineCount": return 1;
                case "GetRawText": return Json;
                case "get_Root":
                    if (_root.ValueKind == JsonValueKind.Undefined)
                        _root = JsonDocument.Parse(Json).RootElement.Clone();
                    return _root;
                default:
                    return targetMethod is { ReturnType.IsValueType: true } && targetMethod.ReturnType != typeof(void) ? Activator.CreateInstance(targetMethod.ReturnType) : null;
            }
        }
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-negpin-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;
    private readonly bool _oldSellWithoutStock = UserPreferences.Instance.SellWithoutStock;

    public InsufficientStockOwnerPinTests()
    {
        UserPreferences.Instance.Language = AppLanguage.Russian;
        UserPreferences.Instance.SellWithoutStock = false; // продажа в минус выключена — иначе allow_negative_stock ушёл бы и без подтверждения
        ServerCapabilities.DirOverride = _dir;
        ServerCapabilities.SetFeaturesForTests();
        ServerCapabilities.Reset();
        DeviceIdentity.DirOverride = _dir;
        DeviceIdentity.ResetForTests();
    }

    public void Dispose()
    {
        UserPreferences.Instance.Language = _oldLanguage;
        UserPreferences.Instance.SellWithoutStock = _oldSellWithoutStock;
        ServerCapabilities.DirOverride = null;
        ServerCapabilities.SetFeaturesForTests();
        DeviceIdentity.DirOverride = null;
        DeviceIdentity.ResetForTests();
        PosApp.ActiveShiftId = null;
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static ApiException Shortage() => new("Недостаточно остатка", 400, JsonDocument.Parse(
        """{"code":"insufficient_stock","errors":[{"code":"insufficient_stock","product_name":"Сахар","available":"1","requested":"3"}]}""").RootElement.Clone());

    private static async Task<PosCheckoutResult?> PayAsync(PosCheckoutService svc, PosCheckoutRequest request)
    {
        var m = typeof(PosCheckoutService).GetMethod("TryQuickCheckoutAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var task = (Task)m.Invoke(svc, new object[] { request, CancellationToken.None, CancellationToken.None, TimeSpan.FromSeconds(30) })!;
        await task;
        return (PosCheckoutResult?)task.GetType().GetProperty("Result")!.GetValue(task);
    }

    private static (PosCheckoutService Svc, ApiProxy Api) Service(Func<int, Exception> refuse)
    {
        PosApp.ActiveShiftId = Guid.NewGuid().ToString();
        var cart = DispatchProxy.Create<ICartService, CartProxy>();
        ((CartProxy)(object)cart).Json = new JsonObject
        {
            ["items"] = new JsonArray(new JsonObject { ["product_id"] = Guid.NewGuid().ToString(), ["product_name"] = "Сахар", ["quantity"] = 3, ["unit_price"] = 10.0 }),
        }.ToJsonString();
        var api = DispatchProxy.Create<ITestSalesApi, ApiProxy>();
        ((ApiProxy)(object)api).Refuse = refuse;
        return (new PosCheckoutService(cart, api, null!, null!, null!, null!, null!), (ApiProxy)(object)api);
    }

    private static PosCheckoutRequest Request() => new() { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30 };

    [Fact]
    public async Task Refusal_ReturnsTheFlag_AndTheRetryGoesWithAllowNegative_UnderTheSameKey()
    {
        var (svc, api) = Service(_ => Shortage());
        var request = Request();

        var first = await PayAsync(svc, request);
        first.Should().NotBeNull("null отправил бы чек старым путём — он без allow_negative_stock получил бы тот же отказ");
        first!.IsSuccess.Should().BeFalse();
        first.InsufficientStock.Should().BeTrue();
        first.InsufficientStockNote.Should().Be("Сахар (есть 1, нужно 3)");
        first.ErrorMessage.Should().Contain("не хватает товара").And.Contain("Сахар");
        api.Bodies.Should().ContainSingle("однозначный отказ — без повторов");
        api.Bodies[0].ContainsKey(NegativeStockPolicy.BodyField).Should().BeFalse();

        request.AllowNegativeStock = true; // владелец подтвердил / PIN владельца
        var retry = await PayAsync(svc, request);
        api.Bodies.Should().HaveCount(2);
        api.Bodies[1][NegativeStockPolicy.BodyField]!.GetValue<bool>().Should().BeTrue();
        // 2026-12-23 (ответ бэкенда #0019a): отказ insufficient_stock ключ не занимает — повтор тем же Idempotency-Key.
        api.Keys[1].Should().Be(api.Keys[0], "отказ ключ не занял — повтор прежним ключом");
        (retry?.InsufficientStock ?? false).Should().BeFalse("второй раз не спрашиваем — касса не зацикливается");
    }

    [Fact]
    public void BodyAndJournal_Helpers()
    {
        var cart = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["product_id"] = Guid.NewGuid().ToString(), ["quantity"] = 1, ["unit_price"] = 5.0 }) }.ToJsonString();
        var shift = Guid.NewGuid().ToString();
        var plain = QuickCheckoutBody.TryBuild(cart, "cash", "5", null, null, shift, null, false, null, false, out _)!;
        var minus = QuickCheckoutBody.TryBuild(cart, "cash", "5", null, null, shift, null, false, null, false, out _, allowNegativeStock: true)!;
        plain.ContainsKey(NegativeStockPolicy.BodyField).Should().BeFalse();
        minus[NegativeStockPolicy.BodyField]!.GetValue<bool>().Should().BeTrue();

        ServerErrorCodes.InsufficientStockJournal(new ApiException("x", 400, JsonDocument.Parse("""{"code":"duplicate_line"}""").RootElement.Clone())).Should().BeNull();
        ServerErrorCodes.InsufficientStockJournal(new ApiException("x", 400, JsonDocument.Parse("""{"code":"insufficient_stock"}""").RootElement.Clone())).Should().BeEmpty();
        BasketPanelViewModel.SaleIntoMinusJournalNote("PIN владельца", "Сахар (есть 1, нужно 3)")
            .Should().Contain("PIN владельца").And.Contain("Сахар (есть 1, нужно 3)");
        BasketPanelViewModel.SaleIntoMinusCancelledText().Should().Contain("не хватает товара").And.NotContainEquivalentOf("сервер");
    }

    [Theory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Turkish)]
    [InlineData(AppLanguage.Uzbek)]
    public void CancelledText_IsTranslated(AppLanguage language)
    {
        UserPreferences.Instance.Language = language;
        BasketPanelViewModel.SaleIntoMinusCancelledText().Should().NotBeNullOrWhiteSpace();
        if (language != AppLanguage.Russian)
        {
            UserPreferences.Instance.Language = AppLanguage.Russian;
            var ru = BasketPanelViewModel.SaleIntoMinusCancelledText();
            UserPreferences.Instance.Language = language;
            BasketPanelViewModel.SaleIntoMinusCancelledText().Should().NotBe(ru);
        }
    }
}
