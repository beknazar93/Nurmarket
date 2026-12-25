using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using MediatR;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Infrastructure;
using NurMarketKassa.ViewModels.Main;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-25 (аудит кассы №16, п. 1–6): PIN на продажу кассиром в минус (negative_sale_pin). Хвост пачки кассиру не помечается флагом; чек без связи / 429 / авария
/// при нехватке пишется в «Некорректные чеки»; плашка «сверх остатка» говорит о PIN; пока настройки не прочитаны — фон осторожный; «PIN принят, но сервер не принял».
/// Настройка выключена / нет признака / владелец — всё как раньше.</summary>
[Collection("ServerFeatures")]
public sealed class KassaAudit16PinTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-audit16-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly AppLanguage _oldLanguage = UserPreferences.Instance.Language;
    private readonly bool _oldSell = UserPreferences.Instance.SellWithoutStock;
    private readonly Func<JsonElement>? _user = EmployeeAccessGate.CurrentUserProvider;
    private readonly Func<string, CatalogProductTileVm?> _lookup = NegativeStockPolicy.TileLookup;
    private readonly Func<DateTime?> _synced = NegativeStockPolicy.LocalStockSyncedUtc;
    private readonly Func<string, bool> _carcass = NegativeStockPolicy.IsCarcassProduct;
    private readonly string? _savedShift = PosApp.ActiveShiftId;
    private readonly IAuthApiService _savedAuth = PosApp.AuthApi;
    private readonly List<string> _names = new();

    public KassaAudit16PinTests()
    {
        UserPreferences.Instance.Language = AppLanguage.Russian;
        UserPreferences.Instance.SellWithoutStock = true;
        ServerCapabilities.DirOverride = _dir;
        ServerCapabilities.SetFeaturesForTests();
        DeviceIdentity.DirOverride = _dir;
        DeviceIdentity.ResetForTests();
        ServerStock.SetPoliciesForTests(null);
        NegativeStockPolicy.LocalStockSyncedUtc = () => DateTime.UtcNow.AddMinutes(-1);
        NegativeStockPolicy.IsCarcassProduct = _ => false;
        PosApp.AuthApi ??= Null<IAuthApiService>();
        ServerOutageMonitor.ResetForTests();
        Role("cashier");
    }

    public void Dispose()
    {
        try
        {
            OfflineDatabase.RemoveIds(OfflinePendingSalesStore.LoadAll()
                .Where(e => _names.Any(n => e.CartJson.Contains(n, StringComparison.Ordinal))).Select(e => e.Id).ToList());
        }
        catch (Exception) { }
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
        ServerOutageMonitor.ResetForTests();
        PosApp.ActiveShiftId = _savedShift;
        PosApp.AuthApi = _savedAuth;
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static void Role(string role)
    {
        var payload = JsonDocument.Parse($$"""{"id":"u1","role":"{{role}}"}""").RootElement.Clone();
        EmployeeAccessGate.CurrentUserProvider = () => payload;
    }

    private static void SalePin(bool on) => ServerStock.SetPoliciesForTests(new StockPolicies("fifo", false, StockPolicies.Allow, StockPolicies.Warn, NegativeSalePin: on));

    /// <summary>Любой товар чека — в кассе с остатком <paramref name="quantity"/> шт.</summary>
    private static void Stock(double quantity) =>
        NegativeStockPolicy.TileLookup = id => new CatalogProductTileVm(id, "Товар " + id[..4], "10.00 сом", false) { Unit = "шт", Quantity = quantity };

    private string NewName(string prefix)
    {
        var name = prefix + "-" + Guid.NewGuid().ToString("N")[..8];
        _names.Add(name);
        return name;
    }

    private static JsonObject Body(string cartJson) =>
        QuickCheckoutBody.TryBuild(cartJson, "cash", "30", null, null, Guid.NewGuid().ToString(), null, false, null, false, out _)!;

    private static string? Blocker(PosCheckoutService svc, string cartJson) =>
        (string?)typeof(PosCheckoutService).GetMethod("BackgroundBlocker", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(svc, [new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30, BackgroundSend = true },
                cartJson, 30.0, Guid.NewGuid().ToString("N"), Body(cartJson)]);

    // ───────────── п. 1: хвост пачки ─────────────

    [Fact]
    public void PackTail_CashierWithPinOn_NotFlagged_OthersAsBefore()
    {
        UserPreferences.Instance.SellWithoutStock = false; // хвост проверяется только при выключенной «Продавать без остатка»
        var body = Body(CartJson([("сахар", 3, 10, 0)]));

        SalePin(false);
        CheckoutRetryPolicy.ShouldCheckPackTail(false, body).Should().BeTrue("настройка выключена — как раньше");
        ServerStock.SetPoliciesForTests(null);
        CheckoutRetryPolicy.ShouldCheckPackTail(false, body).Should().BeTrue("настройки не прочитаны — как раньше");

        SalePin(true);
        CheckoutRetryPolicy.ShouldCheckPackTail(false, body).Should().BeFalse("кассиру флаг за хвост сервер без PIN не примет — чек уходит как есть");

        Role("owner");
        CheckoutRetryPolicy.ShouldCheckPackTail(false, body).Should().BeTrue("владельцу PIN не нужен — как раньше");
    }

    // ───────────── п. 5: настройки ещё не прочитаны ─────────────

    [Fact]
    public void SettingsUnknown_WithCapability_BackgroundIsCautious_ButNoPinPrompt()
    {
        var cart = CartJson([("мука", 3, 10, 0)]);
        var svc = new PosCheckoutService(MakeCart(cart), Null<ISalesApiService>(), null!, null!, null!, null!, Null<IAutonomousAuthService>());
        Stock(2);

        // признака нет — как раньше: «Продавать без остатка» включена, фон без ожидания сервера
        ServerStock.NegativeSalePinUnknown.Should().BeFalse();
        NegativeStockPolicy.CashierMayNeedPin.Should().BeFalse();
        NegativeStockPolicy.EnabledWithoutPinForBackground.Should().BeTrue();
        (Blocker(svc, cart) ?? "").Should().NotContain("остаток проверяет сервер");

        // признак есть, настройки не прочитаны
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.NegativeSalePin);
        ServerStock.SetPoliciesForTests(null);
        ServerStock.NegativeSalePinUnknown.Should().BeTrue();
        NegativeStockPolicy.CashierNeedsPin.Should().BeFalse("окно PIN — только когда сервер попросит");
        NegativeStockPolicy.EnabledWithoutPin.Should().BeTrue("автоповтор как раньше: сервер сам скажет pin_required");
        CheckoutRetryPolicy.Decide(PosCheckoutResult.InsufficientStockFailure("нет", null), false).Should().Be(CheckoutRetryAction.AutoRetryIntoMinus);
        NegativeStockPolicy.CashierMayNeedPin.Should().BeTrue();
        Blocker(svc, cart).Should().Contain("остаток проверяет сервер", "до чтения настроек чек с возможной нехваткой ждёт сервер, а не уходит в фон с offline:true");

        Stock(100);
        (Blocker(svc, cart) ?? "").Should().NotContain("остаток проверяет сервер", "остатка точно хватает — фон как обычно");

        Stock(2);
        Role("owner");
        NegativeStockPolicy.CashierMayNeedPin.Should().BeFalse();
        (Blocker(svc, cart) ?? "").Should().NotContain("остаток проверяет сервер", "владельцу — как раньше");

        Role("cashier");
        SalePin(false);
        ServerStock.NegativeSalePinUnknown.Should().BeFalse("настройки прочитаны: PIN не нужен");
        (Blocker(svc, cart) ?? "").Should().NotContain("остаток проверяет сервер");
    }

    // ───────────── п. 4: плашка «сверх остатка» ─────────────

    [Fact]
    public void OverStockToast_MentionsPinOnlyWhenNeeded()
    {
        SalePin(false);
        NegativeStockPolicy.OverStockAddedToast("Сахар").Should().Be("«Сахар»: остаток будет в минусе.", "настройка выключена — текст как раньше");

        SalePin(true);
        NegativeStockPolicy.OverStockAddedToast("Сахар").Should().StartWith("«Сахар»: остаток будет в минусе.").And.Contain("PIN владельца или администратора");

        Role("admin");
        NegativeStockPolicy.OverStockAddedToast("Сахар").Should().NotContain("PIN");

        Role("cashier");
        foreach (var lang in new[] { AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UserPreferences.Instance.Language = lang;
            NegativeStockPolicy.OverStockAddedToast("X").Should().Contain("PIN", lang.ToString());
        }
    }

    // ───────────── п. 6: PIN принят, а сервер снова просит PIN ─────────────

    [Fact]
    public void PinAccepted_ServerAsksAgain_ClearText_OtherOutcomesUnchanged()
    {
        var again = BasketPanelViewModel.PinAcceptedButRefusedAgain(PosCheckoutResult.InsufficientStockFailure("Не хватает товара", "Сахар", pinRequired: true), "PIN", hadPinToken: false);
        again.IsSuccess.Should().BeFalse();
        again.ErrorMessage.Should().Contain("PIN принят").And.Contain("не принял подтверждение");
        again.StockPinRequired.Should().BeFalse("повторов и нового окна PIN нет");
        again.InsufficientStockNote.Should().Be("Сахар");

        var plain = PosCheckoutResult.InsufficientStockFailure("Не хватает товара", "Сахар");
        BasketPanelViewModel.PinAcceptedButRefusedAgain(plain, "PIN", true).Should().BeSameAs(plain, "обычный отказ по остатку — как раньше");
        var ok = new PosCheckoutResult { IsSuccess = true };
        BasketPanelViewModel.PinAcceptedButRefusedAgain(ok, "PIN", true).Should().BeSameAs(ok);
        var other = PosCheckoutResult.Failed("другое");
        BasketPanelViewModel.PinAcceptedButRefusedAgain(other, "PIN", true).Should().BeSameAs(other);
    }

    // ───────────── п. 2, 3: в очередь без проверки сервера ─────────────

    [Fact]
    public void ShortageSoldWithoutPin_OnlyForCashierWithPinAndShortStock()
    {
        var cart = CartJson([("соль", 3, 10, 0)]);
        Stock(1);

        SalePin(false);
        NegativeStockPolicy.ShortageSoldWithoutPin(cart, false).Should().BeEmpty("настройка выключена — записи нет");

        SalePin(true);
        NegativeStockPolicy.ShortageSoldWithoutPin(cart, false).Should().ContainSingle();
        NegativeStockPolicy.ShortageSoldWithoutPin(cart, allowNegativeStock: true).Should().BeEmpty("PIN на этот чек уже введён");
        Stock(10);
        NegativeStockPolicy.ShortageSoldWithoutPin(cart, false).Should().BeEmpty("остатка хватает");

        Stock(1);
        Role("owner");
        NegativeStockPolicy.ShortageSoldWithoutPin(cart, false).Should().BeEmpty("владельцу PIN не нужен");

        Role("cashier");
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.NegativeSalePin);
        ServerStock.SetPoliciesForTests(null);
        // 2026-12-25 (аудит кассы №17, п. 1): «неизвестно» записи не даёт (признак сервер отдаёт всем — у магазинов без PIN были ложные записи); фон при этом осторожный (тест выше).
        NegativeStockPolicy.ShortageSoldWithoutPin(cart, false).Should().BeEmpty("настройки не прочитаны — записи нет, только при известном PIN");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task SilentServer_CashierShortStock_QueuedAndLoggedForOwner_FlagOffNoLog(bool pinOn, bool expectLog)
    {
        using var fake = new FakeNurCrmServer();
        fake.Slow("POST", "/api/main/pos/checkout/", TimeSpan.FromSeconds(10), "{\"id\":\"sale-x\",\"number\":7,\"status\":\"paid\",\"total\":\"30.00\"}");
        var name = NewName("nopin");
        var cart = CartJson([(name, 3, 10, 0)]);
        PosApp.ActiveShiftId = Guid.NewGuid().ToString();
        var api = await LoggedInAsync(fake);
        var svc = new PosCheckoutService(MakeCart(cart), new SalesApiService(api), new ShiftApiService(api),
            Null<IShiftStateService>(), Null<IReceiptPrinterService>(), Null<IMediator>(), Null<IAutonomousAuthService>());
        Role("cashier");
        Stock(1);
        SalePin(pinOn);

        var result = await svc.CheckoutAsync(new PosCheckoutRequest { PaymentMethod = "cash", CashReceived = "30", PrintReceipt = false, ExpectedTotal = 30 });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.SavedOffline.Should().BeTrue("продажа без связи не останавливается");
        var entry = OfflinePendingSalesStore.LoadAll().Single(e => e.CartJson.Contains(name, StringComparison.Ordinal));
        var logged = IrregularReceiptsStore.LoadAll().Where(e => e.Tag == IrregularReceiptEntry.SoldWithoutPin && (e.Note ?? "").Contains(entry.Id)).ToList();
        if (expectLog)
        {
            logged.Should().ContainSingle("владелец видит продажу в минус без PIN в «Некорректных чеках»");
            logged[0].Note.Should().Contain("без PIN");
            logged[0].Total.Should().BeApproximately(30, 0.01);
        }
        else
            logged.Should().BeEmpty("настройка выключена — как раньше");
    }
}
