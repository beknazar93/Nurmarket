using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Tests.Infrastructure;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-25 (аудит кассы №17, п. 1, 2, 4): настройки склада (negative_sale_pin) сохраняются на диск по аккаунту и берутся после перезапуска без связи;
/// «неизвестно» не пишет «продано без PIN»; запись «продано без PIN» кассир не закрывает без PIN; 403 на settings/stock/ — «известно», а не «неизвестно навсегда».</summary>
[Collection("ServerFeatures")]
public sealed class KassaAudit17PinTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-audit17-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly bool _oldSell = UserPreferences.Instance.SellWithoutStock;
    private readonly string? _oldAccount = UserPreferences.Instance.LastDataAccountKey;
    private readonly Func<JsonElement>? _user = EmployeeAccessGate.CurrentUserProvider;
    private readonly Func<string, CatalogProductTileVm?> _lookup = NegativeStockPolicy.TileLookup;
    private readonly Func<NurMarketApiClient?>? _apiProvider = ServerLoyalty.ApiProvider;
    private readonly Func<DateTime?> _synced = NegativeStockPolicy.LocalStockSyncedUtc;
    private readonly Func<string, bool> _carcass = NegativeStockPolicy.IsCarcassProduct;

    public KassaAudit17PinTests()
    {
        UserPreferences.Instance.SellWithoutStock = true;
        UserPreferences.Instance.LastDataAccountKey = "c:audit17-" + Guid.NewGuid().ToString("N")[..6];
        ServerCapabilities.DirOverride = _dir;
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.NegativeSalePin);
        ServerStock.ResetPoliciesMemoryForTests();
        NegativeStockPolicy.LocalStockSyncedUtc = () => DateTime.UtcNow.AddMinutes(-1);
        NegativeStockPolicy.IsCarcassProduct = _ => false;
        NegativeStockPolicy.TileLookup = id => new CatalogProductTileVm(id, "Товар " + id[..4], "10.00 сом", false) { Unit = "шт", Quantity = 1 };
        Role("cashier");
    }

    public void Dispose()
    {
        UserPreferences.Instance.SellWithoutStock = _oldSell;
        UserPreferences.Instance.LastDataAccountKey = _oldAccount;
        EmployeeAccessGate.CurrentUserProvider = _user;
        NegativeStockPolicy.TileLookup = _lookup;
        NegativeStockPolicy.LocalStockSyncedUtc = _synced;
        NegativeStockPolicy.IsCarcassProduct = _carcass;
        ServerLoyalty.ApiProvider = _apiProvider;
        ServerStock.SetPoliciesForTests(null);
        ServerCapabilities.DirOverride = null;
        ServerCapabilities.SetFeaturesForTests();
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static void Role(string role)
    {
        var payload = JsonDocument.Parse($$"""{"id":"u1","role":"{{role}}"}""").RootElement.Clone();
        EmployeeAccessGate.CurrentUserProvider = () => payload;
    }

    private static string Settings(bool pin) =>
        "{\"costing_method\":\"fifo\",\"batches\":false,\"expired_sale_policy\":\"allow\",\"reserved_sale_policy\":\"warn\",\"negative_sale_pin\":" + (pin ? "true" : "false") + "}";

    private static async Task ReadSettingsAsync(FakeNurCrmServer fake)
    {
        var api = await LoggedInAsync(fake);
        ServerLoyalty.ApiProvider = () => api;
        await ServerStock.RefreshPoliciesAsync();
    }

    // ───────────── п. 1: последние настройки — на диске ─────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Policies_SavedToDisk_LoadedAfterRestartWithoutServer(bool pin)
    {
        using var fake = new FakeNurCrmServer();
        fake.Json("GET", "/api/main/settings/stock/", 200, Settings(pin));
        await ReadSettingsAsync(fake);
        File.Exists(Path.Combine(_dir, "stock-policies.json")).Should().BeTrue();

        ServerStock.ResetPoliciesMemoryForTests(); // «перезапуск» без связи: в памяти пусто, сервер не спрашиваем
        ServerLoyalty.ApiProvider = null;

        ServerStock.NegativeSalePinUnknown.Should().BeFalse("настройки этого аккаунта взяты с диска");
        ServerStock.NegativeSalePinKnownOn.Should().Be(pin);
        NegativeStockPolicy.CashierNeedsPin.Should().Be(pin);
        NegativeStockPolicy.EnabledWithoutPinForBackground.Should().Be(!pin, "PIN выключен — фон как раньше, без ожидания сервера");
        NegativeStockPolicy.ShortageSoldWithoutPin(CartJson([("сода", 3, 10, 0)]), false).Should().HaveCount(pin ? 1 : 0,
            "запись «продано без PIN» — только у магазина, где PIN известно включён");
    }

    [Fact]
    public async Task Policies_OtherAccount_NotTaken()
    {
        using var fake = new FakeNurCrmServer();
        fake.Json("GET", "/api/main/settings/stock/", 200, Settings(true));
        await ReadSettingsAsync(fake);

        ServerLoyalty.ApiProvider = null;
        UserPreferences.Instance.LastDataAccountKey = "c:audit17-other-" + Guid.NewGuid().ToString("N")[..6];
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.NegativeSalePin); // признаки — для нового аккаунта
        ServerStock.ResetPoliciesMemoryForTests();
        ServerStock.NegativeSalePinKnownOn.Should().BeFalse("настройки чужого аккаунта не подмешиваются");
        ServerStock.NegativeSalePinUnknown.Should().BeTrue("для этого аккаунта — первый запуск");
    }

    [Fact]
    public void SettingsUnknown_NoSoldWithoutPinRecord_ButBackgroundCautious()
    {
        ServerStock.NegativeSalePinUnknown.Should().BeTrue("файла нет — самый первый запуск");
        NegativeStockPolicy.ShortageSoldWithoutPin(CartJson([("сода", 3, 10, 0)]), false).Should().BeEmpty("«неизвестно» — без ложных записей");
        NegativeStockPolicy.EnabledWithoutPinForBackground.Should().BeFalse("осторожное решение о фоне по-прежнему учитывает «неизвестно»");
    }

    // ───────────── п. 4: 403 на settings/stock/ ─────────────

    [Fact]
    public async Task Forbidden_IsKnownOff_NotUnknownForever()
    {
        using var fake = new FakeNurCrmServer();
        fake.Error("GET", "/api/main/settings/stock/", 403, "forbidden");
        await ReadSettingsAsync(fake);

        ServerStock.NegativeSalePinUnknown.Should().BeFalse("403 — ответ сервера, а не «ещё не прочитано»");
        ServerStock.NegativeSalePinKnownOn.Should().BeFalse("сохранённых нет — выключено");
        NegativeStockPolicy.EnabledWithoutPinForBackground.Should().BeTrue("магазин без сохранённого PIN — фон как раньше");
    }

    [Fact]
    public async Task Forbidden_UsesLastSaved()
    {
        using (var ok = new FakeNurCrmServer())
        {
            ok.Json("GET", "/api/main/settings/stock/", 200, Settings(true));
            await ReadSettingsAsync(ok);
        }
        ServerStock.ResetPoliciesMemoryForTests();
        using var fake = new FakeNurCrmServer();
        fake.Error("GET", "/api/main/settings/stock/", 403, "forbidden");
        await ReadSettingsAsync(fake);

        ServerStock.NegativeSalePinKnownOn.Should().BeTrue("403 — берутся последние сохранённые настройки");
        ServerStock.NegativeSalePinUnknown.Should().BeFalse();
    }

    // ───────────── п. 2: закрытие записи «продано без PIN» ─────────────

    [Fact]
    public void SoldWithoutPin_CashierNeedsPinToClose_OwnerAndAdminDoNot()
    {
        IrregularReceiptEntry.CloseNeedsOwnerPin(IrregularReceiptEntry.SoldWithoutPin).Should().BeTrue("кассир сам след для владельца не гасит");
        IrregularReceiptEntry.CloseNeedsOwnerPin(IrregularReceiptEntry.InsufficientStock).Should().BeFalse("остальные метки — как раньше");
        IrregularReceiptEntry.CloseNeedsOwnerPin(IrregularReceiptEntry.SoldBelowCost).Should().BeFalse();
        IrregularReceiptEntry.CloseNeedsOwnerPin(null).Should().BeFalse();

        Role("owner");
        IrregularReceiptEntry.CloseNeedsOwnerPin(IrregularReceiptEntry.SoldWithoutPin).Should().BeFalse("владелец закрывает сам");
        Role("admin");
        IrregularReceiptEntry.CloseNeedsOwnerPin(IrregularReceiptEntry.SoldWithoutPin).Should().BeFalse("администратор закрывает сам");
    }
}
