using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-11-28 (владелец, «Автозапчасти»: «добавление товара по каталожным номерам — как при сканере сразу выходили название и марка»): поиск товаров компании по номеру,
/// набранному в «Каталожный номер» / «OEM» новой карточки. Номер в любом написании (пробелы, дефисы, точки, слэши, регистр, кириллица) находит карточку; вхождение и начало номера — нет;
/// товар с тем же основным номером — «тот же товар», совпадение по OEM / кросс-номеру — «аналог» (марка аналога не подставляется). Настройки сферы — общий UserPreferences (значения возвращаются),
/// файл данных запчастей — во временной папке.</summary>
[Collection("UserPreferences")]
public sealed class PartNumberSuggestTests : IDisposable
{
    private readonly string _sphere;
    private readonly string? _detail;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "partsuggest-" + Guid.NewGuid().ToString("N")[..8]);

    public PartNumberSuggestTests()
    {
        var p = UserPreferences.Instance;
        _sphere = p.MarketSphere;
        _detail = p.MarketSphereDetail;
        Directory.CreateDirectory(_dir);
        PartMetaStore.FileOverride = Path.Combine(_dir, "autopart-meta.json");
        PartMetaStore.ResetForTests();
        p.MarketSphere = MarketSpheres.Grocery;
        p.MarketSphereDetail = AutoPartsProfile.Id;
    }

    public void Dispose()
    {
        var p = UserPreferences.Instance;
        p.MarketSphere = _sphere;
        p.MarketSphereDetail = _detail;
        PartMetaStore.FileOverride = null;
        PartMetaStore.ResetForTests();
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static CatalogProductTileVm Tile(string id, string name, string? article, string? brand = null, double qty = 5, string? category = null) =>
        new(id, name, "100.00 сом", false, null) { Article = article, Quantity = qty, Brand = brand, Category = category };

    /// <summary>1 — колодки Bosch (основной номер 0986452041, OEM 04465-0K090, кросс Ferodo FDB1234, подходит к Toyota Camry); 2 — колодки Ferodo с кросс-номером Bosch;
    /// 3 — фильтр Mann (W 712/75); 4 — колодки б/у с тем же номером, нет в наличии; 5 — хлеб без номера.</summary>
    private static List<CatalogProductTileVm> Catalog()
    {
        PartMetaStore.Remember("1", Json("""{"attributes":[{"key":"part_no_norm","value":"0986452041"},{"key":"oem","value":"044650K090"},{"key":"cross_1","value":"FDB1234"},{"key":"fits_1","value":"Toyota Camry 2012-2017"}]}"""));
        PartMetaStore.Remember("2", Json("""{"attributes":[{"key":"cross_1","value":"0986452041"}]}"""));
        PartMetaStore.Remember("3", Json("""{"attributes":[{"key":"part_no_norm","value":"W71275"}]}"""));
        PartMetaStore.Remember("4", Json("""{"attributes":[{"key":"part_no_norm","value":"0986452041"},{"key":"condition","value":"used"}]}"""));
        return new List<CatalogProductTileVm>
        {
            Tile("1", "Колодки тормозные передние", "0 986 452 041", "Bosch", category: "Тормоза"),
            Tile("2", "Колодки Ferodo", "FDB 1234", "Ferodo"),
            Tile("3", "Фильтр масляный", "W 712/75", "Mann"),
            Tile("4", "Колодки б/у", "0986452041", "Bosch", qty: 0),
            Tile("5", "Хлеб", null),
        };
    }

    // ── разбор набранного ──

    [Theory]
    [InlineData("0 986 452 041", "0986452041")]
    [InlineData("0986-452-041", "0986452041")]
    [InlineData("w 712/75", "W71275")]
    [InlineData("04465-0К090", "044650K090")]
    public void Queries_are_normalized(string typed, string expected) =>
        PartNumberSuggest.Queries(new[] { typed }, asMainNumber: true).Should().Equal(expected);

    [Fact]
    public void Queries_drop_short_and_digitless_and_split_lists()
    {
        PartNumberSuggest.Queries(new[] { "12", "ABCDEF", "", null, "   " }, asMainNumber: false).Should().BeEmpty("короткое и без цифр — не ищем");
        PartNumberSuggest.Queries(new[] { "Bosch 0 451 103 316, W 712/94\nOC 983", "0451103316" }, asMainNumber: false).Should().Equal("0451103316", "W71294", "OC983");
        // Поле «Каталожный номер» — один номер: «FDB 1234» не превращается в «1234» (название бренда там не отбрасывается).
        PartNumberSuggest.Queries(new[] { "FDB 1234" }, asMainNumber: true).Should().Equal("FDB1234");
        PartNumberSuggest.Queries(new[] { "FDB 1234" }, asMainNumber: false).Should().Equal("1234"); // в списке OEM первое слово из 3+ букв — бренд
    }

    // ── поиск «тот же товар» ──

    [Theory]
    [InlineData("0 986 452 041")]
    [InlineData("0986452041")]
    [InlineData("0986-452-041")]
    [InlineData("0986.452.041")]
    [InlineData("0986/452/041")]
    public void Main_number_in_any_spelling_finds_the_same_product_with_name_and_brand(string typed)
    {
        var found = PartNumberSuggest.Find(new[] { typed }, Catalog(), asMainNumber: true);
        var first = found.First();
        first.Kind.Should().Be(PartSuggestKind.SameProduct);
        first.Product.Id.Should().Be("1", "в наличии выше, чем нет в наличии (товар 4)");
        first.Name.Should().Be("Колодки тормозные передние");
        first.Brand.Should().Be("Bosch");
        first.Category.Should().Be("Тормоза");
        first.Oem.Should().Equal("044650K090");
        first.Cross.Should().Equal("FDB1234");
        first.Fits.Should().Equal("Toyota Camry 2012-2017");
        found.Select(f => f.Product.Id).Should().BeEquivalentTo(new[] { "1", "4", "2" }, "второй с тем же номером и аналог по кросс-номеру тоже показываются");
        found.Select(f => f.Kind).Should().Equal(PartSuggestKind.SameProduct, PartSuggestKind.SameProduct, PartSuggestKind.Analog);
    }

    [Theory]
    [InlineData("w712/75")]
    [InlineData("W 712-75")]
    [InlineData("Ц 712/75")] // латинская W набрана с русской раскладки
    public void Latin_and_wrong_layout_find_the_same_card(string typed) =>
        PartNumberSuggest.Find(new[] { typed }, Catalog(), asMainNumber: true).Select(f => f.Product.Id).Should().Equal("3");

    [Fact]
    public void Cyrillic_letters_in_the_stored_number_do_not_break_the_match()
    {
        var cyr = new List<CatalogProductTileVm> { Tile("9", "Свеча зажигания", "04465-0К090", "Denso") };
        PartNumberSuggest.Find(new[] { "04465-0K090" }, cyr, true).Select(f => f.Product.Id).Should().Equal("9");
        PartNumberSuggest.Find(new[] { "044650К090" }, cyr, true).Select(f => f.Product.Id).Should().Equal("9");
    }

    [Fact]
    public void Prefix_and_substring_are_not_a_match_and_short_input_finds_nothing()
    {
        var catalog = Catalog();
        PartNumberSuggest.Find(new[] { "0986452" }, catalog, true).Should().BeEmpty("начало номера — не тот же номер");
        PartNumberSuggest.Find(new[] { "986452041" }, catalog, true).Should().BeEmpty("часть номера — не тот же номер");
        PartNumberSuggest.Find(new[] { "09" }, catalog, true).Should().BeEmpty();
        PartNumberSuggest.Find(new[] { "" }, catalog, true).Should().BeEmpty();
    }

    [Fact]
    public void Letter_O_instead_of_zero_matches_with_lower_priority()
    {
        var catalog = new List<CatalogProductTileVm> { Tile("a", "Свеча NGK (точный)", "BKR6E0"), Tile("b", "Свеча NGK (с буквой)", "BKR6EO") };
        var found = PartNumberSuggest.Find(new[] { "BKR6E0" }, catalog, true);
        found.Select(f => f.Product.Id).Should().Equal("a", "b");
    }

    // ── поле OEM и аналоги ──

    [Fact]
    public void Number_typed_into_oem_field_gives_analogs_only_and_does_not_offer_the_brand()
    {
        var found = PartNumberSuggest.Find(new[] { "04465 0K090" }, Catalog(), asMainNumber: false, ownNumber: "NEW 555");
        found.Should().ContainSingle();
        var s = found[0];
        s.Product.Id.Should().Be("1");
        s.Kind.Should().Be(PartSuggestKind.Analog, "из поля OEM — всегда аналог, даже если номер основной у товара");
        s.Via.Should().Be("oem");
        s.Cross.Should().Contain("0986452041", "собственный номер аналога — кросс-номер новой карточки").And.Contain("FDB1234");
    }

    [Fact]
    public void Cross_number_match_is_an_analog_and_own_number_is_not_added_to_cross()
    {
        var found = PartNumberSuggest.Find(new[] { "FDB 1234" }, Catalog(), asMainNumber: true, ownNumber: "FDB 1234");
        // FDB1234 — основной номер товара 2 (тот же товар) и кросс товара 1 (аналог).
        found.First().Product.Id.Should().Be("2");
        found.First().Kind.Should().Be(PartSuggestKind.SameProduct);
        var analog = found.Single(f => f.Kind == PartSuggestKind.Analog);
        analog.Product.Id.Should().Be("1");
        analog.Via.Should().Be("cross");
        analog.Cross.Should().NotContain("FDB1234", "свой номер карточки в её кросс-номера не кладём");
    }

    // ── прочее ──

    [Fact]
    public void Brand_comes_from_the_import_log_when_the_card_has_none_and_result_is_limited()
    {
        var catalog = Catalog();
        catalog[0].Brand = null;
        var found = PartNumberSuggest.Find(new[] { "0986452041" }, catalog, true, brandOf: id => id == "1" ? " Bosch " : null);
        found.First(f => f.Product.Id == "1").Brand.Should().Be("Bosch");
        PartNumberSuggest.Find(new[] { "0986452041" }, catalog, true, max: 1).Should().HaveCount(1);
    }

    [Fact]
    public void Products_without_any_number_are_never_found()
    {
        PartNumberSuggest.Find(new[] { "Хлеб 123" }, Catalog(), true).Should().BeEmpty();
    }
}
