using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Tests.Helpers;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Basket;

/// <summary>2026-11-28 (владелец: «доп. функция в Маркетплейс — в каталоге с весовыми товарами отображать PLU весовых товаров»; кассир не знает PLU и название весового товара):
/// модуль «PLU весовых товаров в каталоге». Правила (PluCatalogRules): кому показывать бейдж «PLU 12», как разбирается число в поиске; включение модуля (по умолчанию выключен,
/// сервер решает, когда знает модуль); поиск каталога — выключен: прежний порядок и состав, включён: точный PLU весового товара первым, «05» находит PLU 5, штрихкоды не затрагиваются.</summary>
[Collection("Wave5Database")]
public sealed class PluCatalogTests : IDisposable
{
    private readonly bool _flag = UserPreferences.Instance.PluCatalogEnabled;
    private readonly string? _account = UserPreferences.Instance.LastDataAccountKey;

    public PluCatalogTests()
    {
        UserPreferences.Instance.LastDataAccountKey = null; // без компании модули сервера не читаются — решает местный признак
        CompanyModules.ResetForTests();
    }

    public void Dispose()
    {
        UserPreferences.Instance.PluCatalogEnabled = _flag;
        UserPreferences.Instance.LastDataAccountKey = _account;
        CompanyModules.ResetForTests();
    }

    private static CatalogProductTileVm Tile(string id, string title, bool weighed, int? plu, string? barcode = null, string? article = null) =>
        new(id, title, "10.00 сом", weighed) { Plu = plu, Barcode = barcode, Article = article, ProductCode = article, Unit = weighed ? "кг" : "шт", Quantity = 10 };

    // ───────────── правила ─────────────

    [Fact]
    public void Badge_is_for_weighed_products_with_plu_only()
    {
        PluCatalogRules.BadgeText(Tile("a", "Сыр", true, 12)).Should().Be("PLU 12");
        PluCatalogRules.BadgeText(Tile("b", "Сыр", true, 1234)).Should().Be("PLU 1234");
        PluCatalogRules.BadgeText(Tile("c", "Чай", false, 12)).Should().BeEmpty("штучный товар — бейджа нет, даже если PLU заполнен");
        PluCatalogRules.BadgeText(Tile("d", "Груши", true, null)).Should().BeEmpty("у товара нет PLU");
        PluCatalogRules.BadgeText(Tile("e", "Груши", true, 0)).Should().BeEmpty("PLU 0 — не задан");
        PluCatalogRules.BadgeText(null).Should().BeEmpty();

        // Весовой по единице «кг» без признака MustWeigh — тоже весовой (как в окне весов).
        var byUnit = new CatalogProductTileVm("f", "Сахар", "10.00 сом", false) { Unit = "кг", Plu = 5 };
        PluCatalogRules.BadgeText(byUnit).Should().Be("PLU 5");

        var tile = Tile("g", "Сыр", true, 9);
        tile.HasPluBadge.Should().BeTrue();
        tile.PluBadgeText.Should().Be("PLU 9");
    }

    [Fact]
    public void Tile_raises_change_when_plu_or_weighed_flag_changes()
    {
        var tile = Tile("a", "Сыр", true, 12);
        var raised = new List<string?>();
        tile.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        tile.Plu = 15;
        raised.Should().Contain(nameof(CatalogProductTileVm.PluBadgeText)).And.Contain(nameof(CatalogProductTileVm.HasPluBadge));
        tile.PluBadgeText.Should().Be("PLU 15");
        raised.Clear();
        tile.Plu = 15;
        raised.Should().BeEmpty("то же значение — без события");
        tile.MustWeigh = false;
        tile.Unit = "шт";
        tile.HasPluBadge.Should().BeFalse("стал штучным — бейджа нет");
        raised.Should().Contain(nameof(CatalogProductTileVm.PluBadgeText));
    }

    [Theory]
    [InlineData("12", 12)]
    [InlineData("012", 12)]
    [InlineData("05", 5)]
    [InlineData(" 7 ", 7)]
    [InlineData("1234", 1234)]
    [InlineData("12345", 12345)]
    [InlineData("0", null)]
    [InlineData("00", null)]
    [InlineData("123456", null)]            // длиннее 5 цифр — не PLU
    [InlineData("4600000000011", null)]     // штрихкод EAN-13 — сканирование не меняется
    [InlineData("20120040", null)]          // EAN-8
    [InlineData("12a", null)]
    [InlineData("1-2", null)]
    [InlineData("сыр", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Query_parse(string? query, int? expected) => PluCatalogRules.ParseQuery(query).Should().Be(expected);

    [Fact]
    public void Exact_match_is_weighed_with_that_plu_only()
    {
        PluCatalogRules.MatchesExact(Tile("a", "Сыр", true, 12), 12).Should().BeTrue();
        PluCatalogRules.MatchesExact(Tile("a", "Сыр", true, 120), 12).Should().BeFalse("«содержит» — не точное совпадение");
        PluCatalogRules.MatchesExact(Tile("a", "Чай", false, 12), 12).Should().BeFalse("штучный товар по PLU не ищется");
        PluCatalogRules.MatchesExact(Tile("a", "Сыр", true, null), 12).Should().BeFalse();
    }

    // ───────────── включение ─────────────

    [Fact]
    public void Module_is_off_by_default_and_follows_the_local_flag_until_the_server_knows_it()
    {
        // Новое поле настроек необязательное: «нет поля» в user-settings.json — выключено (Load присваивает только значение, которое есть в файле).
        var dto = typeof(UserPreferences).GetNestedType("UserPreferencesDto", BindingFlags.NonPublic)!;
        var pluProperty = dto.GetProperty("PluCatalogEnabled")!;
        pluProperty.PropertyType.Should().Be(typeof(bool?), "поле необязательное и обратно совместимое");
        pluProperty.GetValue(JsonSerializer.Deserialize("{}", dto)).Should().BeNull("в старом файле настроек поля нет — Load его не трогает, модуль выключен");

        UserPreferences.Instance.PluCatalogEnabled = false;
        PluCatalogFeature.IsAvailable.Should().BeFalse();
        UserPreferences.Instance.PluCatalogEnabled = true;
        PluCatalogFeature.IsAvailable.Should().BeTrue("включил владелец в Маркетплейсе");
        ModuleIds.PluCatalog.Should().Be("plu_catalog");
    }

    [Fact]
    public void When_the_server_knows_the_module_the_server_decides()
    {
        UserPreferences.Instance.LastDataAccountKey = "c:plu-test";
        UserPreferences.Instance.PluCatalogEnabled = true;
        using var off = JsonDocument.Parse("""{"profile":"grocery","version":"1","modules":[],"items":[{"id":"plu_catalog","enabled":false,"source":"off"}],"catalog":[],"profiles":[]}""");
        CompanyModules.SetForTests(CompanyModulesSnapshot.Parse(off.RootElement), seenProfile: "grocery");
        PluCatalogFeature.IsAvailable.Should().BeFalse("сервер ответил про модуль «выкл» — местный признак его не включает");

        using var on = JsonDocument.Parse("""{"profile":"grocery","version":"2","modules":["plu_catalog"],"items":[{"id":"plu_catalog","enabled":true,"source":"added"}],"catalog":[],"profiles":[]}""");
        CompanyModules.SetForTests(CompanyModulesSnapshot.Parse(on.RootElement), seenProfile: "grocery");
        PluCatalogFeature.IsAvailable.Should().BeTrue();
    }

    // ───────────── поиск каталога ─────────────

    private sealed class FakeCache : ICatalogCacheService
    {
        public Task<CatalogSyncResult> SyncCatalogFullAsync(CancellationToken cancellationToken = default) => Task.FromResult(new CatalogSyncResult { Success = true });

        public bool TryLoadFromDatabase() => true;

        public IReadOnlyList<CatalogProductTileVm> GetProducts() => [];
    }

    private sealed class Online : IConnectivityService
    {
        public Task<bool> IsOnlineAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private static List<CatalogProductTileVm> Shop() =>
    [
        Tile("w12", "Сыр Голландский", true, 12, "0376"),
        Tile("w120", "Колбаса докторская", true, 120, "0377"),
        Tile("p12", "Чай чёрный", false, null, "4612000011"),
        Tile("w5", "Орехи грецкие", true, 5, "0378"),
        Tile("pp7", "Хлеб тостовый", false, 7, "0379"),   // штучный с заполненным PLU
        Tile("w1234", "Яблоки сушёные", true, 1234, "0380"),
    ];

    private static async Task<List<string>> Search(string query)
    {
        using var vm = new CatalogPanelViewModel(new FakeCache(), new InlineDispatcher(), new Online());
        typeof(CatalogPanelViewModel).GetMethod("PublishProducts", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, [Shop(), false]);
        vm.SearchText = query; // поиск с паузой 220 мс
        await Task.Delay(700);
        return vm.Products.Select(p => p.Id).ToList();
    }

    [Fact]
    public async Task Search_with_module_off_is_exactly_as_before()
    {
        UserPreferences.Instance.PluCatalogEnabled = false;
        // «12»: прежний поиск по подстроке во всех полях (в том числе PLU), порядок — по названию.
        var off = await Search("12");
        off.Should().Equal("w120", "w12", "p12", "w1234");
        (await Search("05")).Should().BeEmpty("без модуля «05» PLU 5 не находит");
    }

    [Fact]
    public async Task Search_with_module_on_puts_exact_plu_of_a_weighed_product_first()
    {
        UserPreferences.Instance.PluCatalogEnabled = true;
        var on = await Search("12");
        on.Should().Equal("w12", "w120", "p12", "w1234");
        (await Search("05")).Should().Equal("w5");              // PLU 5 набирается с нулём
        (await Search("012")).Should().Equal("w12");
        (await Search("07")).Should().BeEmpty("штучный товар по PLU не ищется (PLU у него не показывается)");
        (await Search("1234")).First().Should().Be("w1234");
    }

    [Fact]
    public async Task Search_by_barcode_or_name_is_not_changed_by_the_module()
    {
        UserPreferences.Instance.PluCatalogEnabled = false;
        var offBarcode = await Search("4612000011");
        var offName = await Search("сыр");
        UserPreferences.Instance.PluCatalogEnabled = true;
        (await Search("4612000011")).Should().Equal(offBarcode).And.Equal("p12");
        (await Search("сыр")).Should().Equal(offName).And.Equal("w12");
    }
}
