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
using NurMarketKassa.Tests.Checkout;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Audit5;

/// <summary>2026-12-23 (независимый аудит кассы №5): продажа при нехватке — фон при запасе остатка (О-1), старый путь (Б-1), повтор ключа (Б-2), смешанный отказ, тексты окна PIN (У-1).</summary>
[Collection("ServerFeatures")]
public sealed class KassaAudit5Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-a5-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;
    private readonly bool _oldSell = UserPreferences.Instance.SellWithoutStock;
    private readonly Func<string, CatalogProductTileVm?> _lookup = NegativeStockPolicy.TileLookup;
    private readonly Func<DateTime?> _synced = NegativeStockPolicy.LocalStockSyncedUtc;
    private readonly Func<string, bool> _carcass = NegativeStockPolicy.IsCarcassProduct;

    public KassaAudit5Tests()
    {
        UserPreferences.Instance.Language = AppLanguage.Russian;
        ServerCapabilities.DirOverride = _dir;
        ServerCapabilities.SetFeaturesForTests();
        ServerCapabilities.Reset();
        DeviceIdentity.DirOverride = _dir;
        DeviceIdentity.ResetForTests();
        NegativeStockPolicy.LocalStockSyncedUtc = () => DateTime.UtcNow.AddMinutes(-1);
        NegativeStockPolicy.IsCarcassProduct = _ => false;
    }

    public void Dispose()
    {
        UserPreferences.Instance.Language = _oldLanguage;
        UserPreferences.Instance.SellWithoutStock = _oldSell;
        NegativeStockPolicy.TileLookup = _lookup;
        NegativeStockPolicy.LocalStockSyncedUtc = _synced;
        NegativeStockPolicy.IsCarcassProduct = _carcass;
        ServerCapabilities.DirOverride = null;
        ServerCapabilities.SetFeaturesForTests();
        DeviceIdentity.DirOverride = null;
        DeviceIdentity.ResetForTests();
        PosApp.ActiveShiftId = null;
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static ApiException Refusal(string json) => new("Отказ", 400, JsonDocument.Parse(json).RootElement.Clone());

    private static ApiException Shortage() => Refusal(
        """{"code":"insufficient_stock","errors":[{"code":"insufficient_stock","product_name":"Сахар","available":"1","requested":"3"}]}""");

    private static ApiException Mixed() => Refusal(
        """{"code":"insufficient_stock","errors":[{"code":"insufficient_stock","product_name":"Сахар","available":"1","requested":"3"},{"code":"expired_batch","product_name":"Кефир"}]}""");

    /// <summary>Сервер для повтора ключа: попытка 1 — таймаут, дальше — отказ; журнал ключей отвечает <see cref="Record"/>.</summary>
    public class RetryApiProxy : DispatchProxy
    {
        public readonly List<string?> Keys = new();
        public Func<int, Exception> Answer = _ => new TaskCanceledException();
        public IdempotencyRecord? Record;
        public int Lookups;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "PosQuickCheckoutAsync":
                    Keys.Add(args![1] as string);
                    return Task.FromException<JsonElement>(Answer(Keys.Count));
                case "PosIdempotencyRecordAsync":
                    Lookups++;
                    return Task.FromResult(Record);
                default:
                    throw new NotSupportedException(targetMethod?.Name);
            }
        }
    }

    private const string SugarId = "5a5a5a5a-0000-4000-8000-000000000001";

    private static string CartJson(double qty = 3) => new JsonObject
    {
        ["items"] = new JsonArray(new JsonObject { ["product_id"] = SugarId, ["product_name"] = "Сахар", ["quantity"] = qty, ["unit_price"] = 10.0 }),
    }.ToJsonString();

    private static (PosCheckoutService Svc, T Api) Service<T>() where T : DispatchProxy
    {
        PosApp.ActiveShiftId = Guid.NewGuid().ToString();
        var cart = MakeCart(CartJson());
        var api = DispatchProxy.Create<InsufficientStockOwnerPinTests.ITestSalesApi, T>();
        return (new PosCheckoutService(cart, api, null!, null!, null!, null!, Null<IAutonomousAuthService>()), (T)(object)api);
    }

    private static async Task<PosCheckoutResult?> PayAsync(PosCheckoutService svc, PosCheckoutRequest request)
    {
        var m = typeof(PosCheckoutService).GetMethod("TryQuickCheckoutAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var task = (Task)m.Invoke(svc, [request, CancellationToken.None, CancellationToken.None, TimeSpan.FromSeconds(30)])!;
        await task;
        return (PosCheckoutResult?)task.GetType().GetProperty("Result")!.GetValue(task);
    }

    private static PosCheckoutRequest Cash() => new() { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30 };

    private void Stock(double quantity, bool weighted = false) =>
        NegativeStockPolicy.TileLookup = id => id == SugarId ? new CatalogProductTileVm(SugarId, "Сахар", "10.00 сом", weighted) { Unit = weighted ? "кг" : "шт", Quantity = quantity } : null;

    private static JsonObject Body(double qty) => QuickCheckoutBody.TryBuild(CartJson(qty), "cash", "30", null, null, Guid.NewGuid().ToString(), null, false, null, false, out _)!;

    // ---------------- О-1: фон при выключенной «Продавать без остатка», если местного остатка точно хватает

    [Fact]
    public void LocalStock_ClearlyEnough_NoWait_OtherwiseWait()
    {
        Stock(100);
        NegativeStockPolicy.WhyWaitForServerStock(Body(3)).Should().BeNull("100 на складе, нужно 3 — запас большой");
        Stock(4);
        NegativeStockPolicy.WhyWaitForServerStock(Body(3)).Should().Contain("грани", "запас меньше 2 шт — ждём сервер");
        Stock(2);
        NegativeStockPolicy.WhyWaitForServerStock(Body(3)).Should().NotBeNull("не хватает — ждём сервер");
        Stock(100);
        NegativeStockPolicy.LocalStockSyncedUtc = () => DateTime.UtcNow.AddHours(-1);
        NegativeStockPolicy.WhyWaitForServerStock(Body(3)).Should().Contain("не свежий");
        NegativeStockPolicy.LocalStockSyncedUtc = () => DateTime.UtcNow;
        NegativeStockPolicy.IsCarcassProduct = _ => true;
        NegativeStockPolicy.WhyWaitForServerStock(Body(3)).Should().Contain("туша");
        NegativeStockPolicy.IsCarcassProduct = _ => false;
        Stock(0, weighted: true);
        NegativeStockPolicy.WhyWaitForServerStock(Body(3)).Should().NotBeNull("весовой без известного остатка — ждём сервер");
        NegativeStockPolicy.TileLookup = _ => null;
        NegativeStockPolicy.WhyWaitForServerStock(Body(3)).Should().Contain("не найден");
        NegativeStockPolicy.WhyWaitForServerStock(null).Should().NotBeNull();
    }

    [Fact]
    public void Blocker_SettingOff_EnoughStock_GoesToBackground()
    {
        UserPreferences.Instance.SellWithoutStock = false;
        var (svc, _) = Service<InsufficientStockOwnerPinTests.ApiProxy>();
        var request = new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30, BackgroundSend = true };
        string? Blocker(JsonObject body) => (string?)typeof(PosCheckoutService).GetMethod("BackgroundBlocker", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(svc, [request, CartJson(), 30.0, Guid.NewGuid().ToString("N"), body]);

        Stock(100);
        (Blocker(Body(3)) ?? "").Should().NotContain("Продавать без остатка", "остатка точно хватает — чек не ждёт сервер");
        Stock(3);
        Blocker(Body(3)).Should().Contain("Продавать без остатка", "остаток на грани — ждём ответ сервера");
    }

    // ---------------- Б-2: отказ «не хватает» на повтор отправленного ключа — сначала журнал ключей

    [Fact]
    public async Task ShortageOnKeyRetry_JournalSaysNoSale_OwnerPin_NotQueue()
    {
        UserPreferences.Instance.SellWithoutStock = false;
        var (svc, api) = Service<RetryApiProxy>();
        api.Answer = n => n == 1 ? new TaskCanceledException() : Shortage();
        api.Record = new IdempotencyRecord(false, null, null, "idempotency_key_not_found", null);

        var result = await PayAsync(svc, Cash());

        api.Keys.Should().HaveCount(2).And.OnlyContain(k => k == api.Keys[0], "повтор — тем же ключом");
        api.Lookups.Should().Be(1, "отказу на повтор не верим — спрашиваем журнал ключей");
        result.Should().NotBeNull();
        result!.InsufficientStock.Should().BeTrue("продажи по ключу нет — окно PIN, а не очередь с offline:true");
        result.SavedOffline.Should().BeFalse();
        result.ErrorMessage.Should().NotContain("настройк");
    }

    [Fact]
    public async Task NoSaleByKey_OnlyForClearAnswers()
    {
        var m = typeof(PosCheckoutService).GetMethod("NoSaleByKeyAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var api = DispatchProxy.Create<InsufficientStockOwnerPinTests.ITestSalesApi, RetryApiProxy>();
        var proxy = (RetryApiProxy)(object)api;
        async Task<bool> Ask(IdempotencyRecord? r)
        {
            proxy.Record = r;
            return await (Task<bool>)m.Invoke(null, [api, "k", CancellationToken.None])!;
        }

        (await Ask(new IdempotencyRecord(false, null, null, null, null))).Should().BeTrue("ключа нет — продажи нет");
        (await Ask(new IdempotencyRecord(true, "failed", null, null, null))).Should().BeTrue("прошлая попытка не удалась");
        (await Ask(new IdempotencyRecord(true, "done", 400, "insufficient_stock", "POST /main/pos/checkout/"))).Should().BeTrue("сохранён отказ");
        (await Ask(new IdempotencyRecord(true, "done", 201, null, "POST /main/pos/checkout/"))).Should().BeFalse("продажа проведена — очередь тем же ключом");
        (await Ask(new IdempotencyRecord(true, "in_progress", null, null, null))).Should().BeFalse();
        (await Ask(null)).Should().BeFalse("журнал молчит — исход неизвестен");
    }

    // ---------------- п. 5: смешанный отказ — без флага, честный список

    [Fact]
    public void MixedRefusal_IsRecognised_FromTopOrNestedCodes()
    {
        ServerErrorCodes.IsMixedStockRefusal(Mixed()).Should().BeTrue();
        ServerErrorCodes.IsMixedStockRefusal(Refusal("""{"code":"reserved_stock","errors":[{"code":"insufficient_stock","product_name":"Сахар"}]}""")).Should().BeTrue();
        ServerErrorCodes.IsMixedStockRefusal(Shortage()).Should().BeFalse();
        ServerErrorCodes.IsMixedStockRefusal(Refusal("""{"code":"expired_batch"}""")).Should().BeFalse("только просрочка — не нехватка");
        var text = ServerErrorCodes.MixedStockRefusalText(Mixed());
        text.Should().Contain("Сахар").And.Contain("Кефир").And.Contain("просроченная партия").And.Contain("по PIN нельзя");
    }

    [Fact]
    public async Task MixedRefusal_NoPinOffer_NoFlag()
    {
        UserPreferences.Instance.SellWithoutStock = false;
        var (svc, api) = Service<InsufficientStockOwnerPinTests.ApiProxy>();
        api.Refuse = _ => Mixed();

        var result = await PayAsync(svc, Cash());

        result.Should().NotBeNull();
        result!.IsSuccess.Should().BeFalse();
        result.InsufficientStock.Should().BeFalse("allow_negative_stock снял бы и просрочку — PIN не предлагаем");
        result.ErrorMessage.Should().Contain("Кефир");
        api.Bodies.Should().ContainSingle().Which.ContainsKey(NegativeStockPolicy.BodyField).Should().BeFalse();
    }

    // ---------------- Б-1: старый путь при нехватке — тот же признак, что у быстрого

    [Fact]
    public void LegacyPath_Shortage_OffersPin_OrExplains()
    {
        var first = PosCheckoutService.LegacyStockRefusal(Shortage(), allowNegativeStock: false);
        first.Should().NotBeNull();
        first!.InsufficientStock.Should().BeTrue("окно кассы предложит PIN или повторит с флагом");
        first.InsufficientStockNote.Should().Be("Сахар (есть 1, нужно 3)");

        var again = PosCheckoutService.LegacyStockRefusal(Shortage(), allowNegativeStock: true);
        again!.InsufficientStock.Should().BeFalse("уже подтверждено — второй раз не спрашиваем");
        again.ErrorMessage.Should().Contain("Уберите");

        PosCheckoutService.LegacyStockRefusal(Mixed(), false)!.InsufficientStock.Should().BeFalse();
        PosCheckoutService.LegacyStockRefusal(Refusal("""{"code":"duplicate_line"}"""), false).Should().BeNull();
    }

    // ---------------- У-1 / У-3: текст окна PIN — без совета про настройку и на языке кассы

    [Fact]
    public void PinWindowText_NoSettingsHint_AndLocalized()
    {
        ServerErrorCodes.InsufficientStockText(Shortage(), settingsHint: false).Should().NotContain("настройк").And.Contain("Сахар");
        ServerErrorCodes.InsufficientStockText(Shortage()).Should().NotContain("включите", "кассиру (не владельцу) настройку не советуем");
        UserPreferences.Instance.Language = AppLanguage.Kyrgyz;
        ServerErrorCodes.InsufficientStockText(Shortage(), settingsHint: false).Should().Contain("жетишсиз");
        ServerErrorCodes.MixedStockRefusalText(Mixed()).Should().Contain("PIN менен минуска");
    }
    // ---------------- 2026-12-23 (аудит №6 кассы): Н-1 туша → нехватка → PIN → повтор; Н-2 коды отказа в очереди; подпись остатка при смене языка

    private static string CarcassCartJson() => new JsonObject
    {
        ["items"] = new JsonArray(new JsonObject
        {
            ["product_id"] = SugarId, ["product_name"] = "Сахар", ["quantity"] = 3.0, ["unit_price"] = 10.0,
            [ReceiptSnapshotCartEditor.CarcassIdField] = "c4c4c4c4-0000-4000-8000-000000000001",
        }),
    }.ToJsonString();

    private static bool HasCarcass(JsonObject body) =>
        body["items"] is JsonArray items && items.OfType<JsonObject>().Any(i => i.ContainsKey(QuickCheckoutBody.CarcassIdField));

    [Fact]
    public async Task CarcassRefusal_ThenShortage_PinRetry_GoesQuickWithoutCarcass()
    {
        UserPreferences.Instance.SellWithoutStock = false;
        ServerCarcasses.ResetForTests();
        ServerCarcasses.ModuleOverrideForTests = true;
        try
        {
            PosApp.ActiveShiftId = Guid.NewGuid().ToString();
            var api = DispatchProxy.Create<InsufficientStockOwnerPinTests.ITestSalesApi, InsufficientStockOwnerPinTests.ApiProxy>();
            var proxy = (InsufficientStockOwnerPinTests.ApiProxy)(object)api;
            proxy.Refuse = n => n == 1 ? Refusal("""{"code":"carcass_not_found"}""") : Shortage();
            var svc = new PosCheckoutService(MakeCart(CarcassCartJson()), api, null!, null!, null!, null!, Null<IAutonomousAuthService>());

            (await PayAsync(svc, Cash())).Should().BeNull("отказ по туше — старый путь без carcass_id");
            HasCarcass(proxy.Bodies[0]).Should().BeTrue("первая отправка — с выбранной тушей");

            // старый путь ответил нехваткой: повтор с флагом уйдёт быстрым путём — PIN предлагаем
            var legacy = PosCheckoutService.LegacyStockRefusal(Shortage(), false, () => svc.QuickRetryCanSellIntoMinus(Cash()));
            legacy!.InsufficientStock.Should().BeTrue("повтор «в минус» возможен — окно PIN");

            await PayAsync(svc, new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30, AllowNegativeStock = true });
            proxy.Bodies.Should().HaveCount(2, "повтор после PIN ушёл быстрым путём");
            HasCarcass(proxy.Bodies[1]).Should().BeFalse("туша уже отклонена — повтор без carcass_id, сервер спишет по FIFO");
            proxy.Bodies[1][NegativeStockPolicy.BodyField]!.GetValue<bool>().Should().BeTrue();
        }
        finally
        {
            ServerCarcasses.ModuleOverrideForTests = null;
            ServerCarcasses.ResetForTests();
        }
    }

    [Fact]
    public void LegacyShortage_QuickRetryImpossible_NoPin_ExplainsAtOnce()
    {
        var (svc, _) = Service<InsufficientStockOwnerPinTests.ApiProxy>();
        PosApp.ActiveShiftId = "offline-shift-1"; // смена без серверного id — флаг понимает только быстрый путь, PIN был бы напрасным

        svc.QuickRetryCanSellIntoMinus(Cash()).Should().BeFalse();
        var result = PosCheckoutService.LegacyStockRefusal(Shortage(), false, () => svc.QuickRetryCanSellIntoMinus(Cash()));
        result!.InsufficientStock.Should().BeFalse("PIN не спрашиваем");
        result.ErrorMessage.Should().Contain("Уберите");
    }

    [Fact]
    public void QueueRefusalCodes_PinOnlyForPureShortage()
    {
        ServerErrorCodes.IsPureShortage(ServerErrorCodes.AllCodes(Shortage())).Should().BeTrue();
        ServerErrorCodes.IsPureShortage(ServerErrorCodes.AllCodes(Mixed())).Should().BeFalse("флаг снял бы и запрет просрочки");
        var reserved = ServerErrorCodes.AllCodes(Refusal("""{"code":"reserved_stock","detail":"stock reserved"}"""));
        ServerErrorCodes.IsPureShortage(reserved).Should().BeFalse("reserved_stock — не нехватка, хоть в тексте и есть «stock»");
        ServerErrorCodes.HasStockCode(reserved).Should().BeTrue("но в группу «остаток» чек попадает");
        ServerErrorCodes.IsPureShortage(null).Should().BeFalse("старая запись без кодов — PIN не предлагаем");
        ServerErrorCodes.IsPureShortage(new List<string>()).Should().BeFalse();
    }

    [Fact]
    public void StockLabel_FollowsLanguageChange()
    {
        var tile = new CatalogProductTileVm("5a5a5a5a-0000-4000-8000-0000000000aa", "Тест-язык", "10.00 сом", false) { Unit = "шт", Quantity = 10 };
        ProductUnitNormalizer.TryPrepareCatalogTile(tile).Should().BeTrue();
        tile.StockInfo.Should().Contain("шт.");
        CatalogCacheService.Products.Add(tile);
        try
        {
            UserPreferences.Instance.Language = AppLanguage.Kyrgyz;
            Tr.NotifyLanguageChanged();
            tile.StockInfo.Should().Contain("даана", "подпись остатка перечитана на новом языке");
        }
        finally
        {
            CatalogCacheService.Products.Remove(tile);
        }
    }
}
