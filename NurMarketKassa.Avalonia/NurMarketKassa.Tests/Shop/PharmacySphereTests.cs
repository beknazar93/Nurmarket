using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-17 (сфера «Аптека», код pharmacy): профиль на 5 языках, карточка лекарства в атрибутах сервера (МНН, форма, дозировка, производитель, «по рецепту»), склейка с чужими атрибутами,
/// кэш по товарам, значок и строка плитки, напоминание «Проверьте рецепт», срок «скоро выйдет», поиск и аналоги по МНН. Ключевое правило: вне «Аптеки» плитки, поиск и тело запроса такие же, как раньше.
/// Настройки — общий UserPreferences.Instance (значения возвращаются), файл данных лекарств — во временной папке.</summary>
[Collection("UserPreferences")]
public sealed class PharmacySphereTests : IDisposable
{
    private readonly string _sphere;
    private readonly string? _detail;
    private readonly List<string> _hidden;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "pharmacy-" + Guid.NewGuid().ToString("N")[..8]);

    public PharmacySphereTests()
    {
        var p = UserPreferences.Instance;
        _sphere = p.MarketSphere;
        _detail = p.MarketSphereDetail;
        _hidden = p.HiddenSections.ToList();
        Directory.CreateDirectory(_dir);
        PharmacyMetaStore.FileOverride = Path.Combine(_dir, "pharmacy-meta.json");
        PharmacyMetaStore.ResetForTests();
    }

    public void Dispose()
    {
        var p = UserPreferences.Instance;
        p.MarketSphere = _sphere;
        p.MarketSphereDetail = _detail;
        p.HiddenSections = _hidden;
        PharmacyMetaStore.FileOverride = null;
        PharmacyMetaStore.ResetForTests();
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static void SetSphere(string baseSphere, string? detail)
    {
        var p = UserPreferences.Instance;
        p.MarketSphere = baseSphere;
        p.MarketSphereDetail = detail;
    }

    private static void Pharmacy() => SetSphere(MarketSpheres.Grocery, PharmacyProfile.Id);

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static CatalogProductTileVm Tile(string id, string name, double qty = 5, string price = "100.00 сом") =>
        new(id, name, price, false, null) { Quantity = qty };

    private const string ParacetamolCard = """
        {"id":"p1","name":"Панадол","attributes":[
          {"key":"inn","value":"Парацетамол"},{"key":"drug_form","value":"Таблетки"},{"key":"drug_dose","value":"500 мг"},
          {"key":"drug_maker","value":"GSK"},{"key":"rx_required","value":0},{"key":"x_site","value":"a"}]}
        """;

    // ── профиль ──

    [Fact]
    public void Profile_is_registered_with_grocery_base_icon_and_five_complete_languages()
    {
        var p = SphereCatalog.TryGet(PharmacyProfile.Id);
        p.Should().NotBeNull();
        p!.BaseBehavior.Should().Be(MarketSpheres.Grocery, "на сервер уходит grocery");
        MarketSpheres.Normalize("pharmacy").Should().Be(MarketSpheres.Grocery);
        p.Title.IsComplete.Should().BeTrue();
        p.ShortTitle.IsComplete.Should().BeTrue();
        p.Description.IsComplete.Should().BeTrue();
        p.Title.Ru.Should().Be("Аптека");
        p.IconKey.Should().Be("pill", "у сферы свой значок — не пазл и не шаблон");
        p.Icon.Should().NotBeNullOrWhiteSpace();
        p.ChoiceVisible.Should().BeTrue();
        p.ShowProductDetails.Should().BeTrue();
        p.Description.Ru.Should().Contain("МНН").And.Contain("рецепт");
        p.Units.Should().NotBeEmpty().And.OnlyContain(u => u.Name.IsComplete && !u.Fractional);
        p.Units.Select(u => u.Code).Should().Contain(new[] { "pcs", "pack", "blister", "tab" });
        p.CategoryHints.Should().NotBeEmpty().And.OnlyContain(c => c.IsComplete);
        PharmacyProfile.Forms.Should().OnlyContain(f => f.IsComplete);
        PharmacyProfile.PackTemplates.Should().NotBeEmpty().And.OnlyContain(t => t.Title.IsComplete && int.Parse(t.Qty) >= 2);
        SphereCatalog.Resolve("grocery", "pharmacy").Id.Should().Be("pharmacy");
        SphereCatalog.Resolve("clothing", "pharmacy").Id.Should().Be("clothing", "база не совпала — профиль не применяется");
    }

    [Fact]
    public void Profile_is_in_the_choice_list_after_autoparts_and_choosing_it_hides_scales_only_for_it()
    {
        SphereCatalog.ChoiceList().Select(x => x.Id).Should().Equal("grocery", "hozmag", "stroymag", "clothing", "electronics", "bazaar", "autoparts", "pharmacy", "stationery", "services");
        SetSphere(MarketSpheres.Grocery, null);
        UserPreferences.Instance.HiddenSections = new List<string>();
        MarketSpheres.Set("pharmacy");
        MarketSpheres.IsPharmacy.Should().BeTrue();
        MarketSpheres.Profile.Id.Should().Be("pharmacy");
        UserPreferences.Instance.MarketSphere.Should().Be(MarketSpheres.Grocery);
        SectionVisibility.IsHidden("scales").Should().BeTrue("в аптеке весового товара нет");

        SectionVisibility.Set("scales", false); // тумблер остаётся: владелец может вернуть раздел
        SectionVisibility.IsHidden("scales").Should().BeFalse();

        MarketSpheres.Set("grocery");
        MarketSpheres.IsPharmacy.Should().BeFalse();
        SectionVisibility.IsHidden("scales").Should().BeFalse("другие сферы раздел не прячут");
    }

    [Theory]
    [InlineData("""{"market_profile":"pharmacy"}""")]
    [InlineData("""{"market_sphere":"pharmacy"}""")]
    public void Server_value_pharmacy_is_read_as_the_exact_sphere(string json)
    {
        MarketSphereSync.ResetForTests();
        using var doc = JsonDocument.Parse(json);
        MarketSphereSync.RememberFromCompanyJson("co-pharmacy", doc.RootElement);
        MarketSphereSync.ServerSphere.Should().Be(MarketSpheres.Grocery);
        MarketSphereSync.ServerDetail.Should().Be("pharmacy");
        MarketSphereSync.ResetForTests();
    }

    // ── карточка лекарства в атрибутах ──

    [Fact]
    public void Card_is_parsed_from_attributes_and_other_keys_are_ignored()
    {
        var info = PharmacyInfo.Parse(Json(ParacetamolCard))!;
        info.Inn.Should().Be("Парацетамол");
        info.Form.Should().Be("Таблетки");
        info.Dose.Should().Be("500 мг");
        info.Maker.Should().Be("GSK");
        info.Rx.Should().BeFalse("rx_required = 0 — явная отметка «без рецепта»");
        info.RxRequired.Should().BeFalse();
        info.Line.Should().Be("Парацетамол · 500 мг · Таблетки");

        PharmacyInfo.Parse(Json("""{"attributes":[{"key":"part_no_norm","value":"123"}]}""")).Should().BeNull("лекарства нет — только чужие ключи");
        PharmacyInfo.Parse(Json("""{"name":"x"}""")).Should().BeNull("у карточки нет поля attributes");
        PharmacyInfo.Parse(Json("""{"attributes":[{"key":"rx_required","value":"1"}]}"""))!.RxRequired.Should().BeTrue();
        PharmacyInfo.Parse(Json("""{"attributes":[{"key":"rx_required","value":true}]}"""))!.RxRequired.Should().BeTrue();
    }

    [Fact]
    public void Attributes_are_built_by_server_rules_and_rx_goes_as_a_number()
    {
        var info = new PharmacyInfo { Inn = "ибупрофен", Form = "Капсулы", Dose = "200 мг", Maker = new string('я', 80), Rx = true };
        var attrs = info.BuildAttributes();
        attrs.Select(a => a.Key).Should().Equal("inn", "drug_form", "drug_dose", "drug_maker", "rx_required");
        attrs.Single(a => a.Key == "drug_maker").Value.Length.Should().Be(PharmacyInfo.MaxValueLength);
        attrs.Should().OnlyContain(a => AutoPartAttrWire.IsValidKey(a.Key), "ключи — латиница до 32 знаков с буквы");

        var wire = AutoPartAttrWire.ToWire(attrs);
        var json = JsonSerializer.Serialize(wire);
        json.Should().Contain("\"key\":\"rx_required\",\"value\":1").And.NotContain("true");
        JsonDocument.Parse(json).RootElement[0].GetProperty("value").GetString().Should().Be("ибупрофен");

        new PharmacyInfo().BuildAttributes().Should().BeEmpty("пустая карточка ничего не пишет");
        new PharmacyInfo { Rx = false }.BuildAttributes().Should().ContainSingle(a => a.Key == "rx_required" && a.Value == "0");
    }

    [Fact]
    public void Merge_keeps_foreign_and_part_keys_and_replaces_only_pharmacy_keys()
    {
        var server = new List<AutoPartAttr>
        {
            new() { Key = "part_no_norm", Value = "A1" }, new() { Key = "x_site", Value = "s" },
            new() { Key = "inn", Value = "старое" }, new() { Key = "drug_maker", Value = "Old" },
        };
        var own = new PharmacyInfo { Inn = "парацетамол", Dose = "500 мг" }.BuildAttributes();

        var merged = AutoPartAttrWire.Merge(own, server, pharmacy: true);

        merged.Select(a => a.Key).Should().BeEquivalentTo(new[] { "part_no_norm", "x_site", "inn", "drug_dose" });
        merged.Single(a => a.Key == "inn").Value.Should().Be("парацетамол");
        merged.Should().NotContain(a => a.Key == "drug_maker", "производителя в окне очистили — он убирается");

        // прежнее правило запчастей не изменилось: по умолчанию ключи лекарства — «чужие» и остаются
        AutoPartAttrWire.Merge(new List<AutoPartAttr> { new() { Key = "oem", Value = "X1" } }, server).Select(a => a.Key)
            .Should().Contain(new[] { "x_site", "inn", "drug_maker", "oem" }).And.NotContain("part_no_norm");
    }

    // ── кэш и плитка ──

    [Fact]
    public void Store_remembers_the_card_survives_restart_and_forgets_removed_data()
    {
        PharmacyMetaStore.Remember("p1", Json(ParacetamolCard));
        PharmacyMetaStore.Get("p1")!.Inn.Should().Be("Парацетамол");
        PharmacyMetaStore.SaveIfDirty();
        File.Exists(Path.Combine(_dir, "pharmacy-meta.json")).Should().BeTrue();

        PharmacyMetaStore.ResetForTests();
        PharmacyMetaStore.Get("p1")!.Dose.Should().Be("500 мг", "после перезапуска карточка читается из файла");

        PharmacyMetaStore.Remember("p1", Json("""{"name":"список без атрибутов"}"""));
        PharmacyMetaStore.Get("p1").Should().NotBeNull("ответ без поля attributes ничего не стирает");

        PharmacyMetaStore.Remember("p1", Json("""{"attributes":[{"key":"x_site","value":"a"}]}"""));
        PharmacyMetaStore.Get("p1").Should().BeNull("сервер больше не хранит ключей лекарства — запись удалена");

        PharmacyMetaStore.Remember("p0", Json("""{"attributes":[{"key":"x_site","value":"a"}]}"""));
        PharmacyMetaStore.Get("p0").Should().BeNull("у не-аптечных товаров запись не создаётся");
    }

    [Fact]
    public void Tile_shows_rx_badge_and_line_only_in_pharmacy()
    {
        PharmacyMetaStore.Set("p1", new PharmacyInfo { Inn = "парацетамол", Dose = "500 мг", Form = "таблетки", Rx = true });
        var tile = Tile("p1", "Панадол");

        SetSphere(MarketSpheres.Grocery, null);
        tile.Drug.Should().BeNull("вне «Аптеки» данные лекарства плитке не видны");
        tile.HasPartBadge.Should().BeFalse();
        tile.PartTileLine.Should().BeEmpty();

        Pharmacy();
        tile.Drug.Should().NotBeNull();
        tile.HasPartBadge.Should().BeTrue();
        tile.PartBadgeText.Should().Be(PharmacyProfile.RxBadge);
        tile.PartTileLine.Should().Be("парацетамол · 500 мг · таблетки");
        tile.HasPartLine.Should().BeTrue();

        PharmacyMetaStore.Set("p2", new PharmacyInfo { Inn = "ибупрофен" });
        Tile("p2", "Нурофен").HasPartBadge.Should().BeFalse("без рецепта значка нет");
        Tile("p3", "Бинт").PartTileLine.Should().BeEmpty("у товара без карточки лекарства плитка прежняя");
    }

    // ── правила кассира ──

    [Fact]
    public void Rx_reminder_is_needed_only_for_prescription_medicines()
    {
        PharmacyRules.NeedsRxCheck(new PharmacyInfo { Rx = true }).Should().BeTrue();
        PharmacyRules.NeedsRxCheck(new PharmacyInfo { Rx = false }).Should().BeFalse();
        PharmacyRules.NeedsRxCheck(new PharmacyInfo { Inn = "x" }).Should().BeFalse();
        PharmacyRules.NeedsRxCheck(null).Should().BeFalse();
        PharmacyRules.RxCheckText("Амоксиклав").Should().Contain("Амоксиклав");
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(29, true)]
    [InlineData(30, true)]
    [InlineData(31, false)]
    [InlineData(-1, false)]   // просрочку обрабатывает ExpiredSaleGuard
    public void Expiring_soon_means_zero_to_thirty_days_and_not_expired(int daysLeft, bool expected)
    {
        var today = new DateTime(2026, 12, 17);
        var mark = new ProductExpiryIndex.Mark("p1", "Нурофен", today.AddDays(daysLeft), daysLeft, daysLeft < 0, 3);
        PharmacyRules.IsExpiringSoon(mark, today).Should().Be(expected);
        PharmacyRules.IsExpiringSoon(null, today).Should().BeFalse();
        if (expected)
            PharmacyRules.ExpiringSoonText("Нурофен", mark, today).Should().Contain("Нурофен").And.Contain(mark.Date.ToString("dd.MM.yyyy"));
    }

    // ── поиск и аналоги по МНН ──

    [Fact]
    public void Search_by_inn_finds_medicines_by_active_substance_only_in_pharmacy()
    {
        PharmacyMetaStore.Set("p1", new PharmacyInfo { Inn = "парацетамол" });
        var tile = Tile("p1", "Панадол");
        var search = typeof(CatalogPanelViewModel).GetMethod("MatchesSearch", BindingFlags.NonPublic | BindingFlags.Static, new[] { typeof(CatalogProductTileVm), typeof(string) })!;
        bool Match(string q) => (bool)search.Invoke(null, new object[] { tile, q })!;

        SetSphere(MarketSpheres.Grocery, null);
        Match("парацетамол").Should().BeFalse("вне «Аптеки» поиск как прежде — по названию");
        Pharmacy();
        Match("парацет").Should().BeTrue();
        Match("ПАРАЦЕТАМОЛ").Should().BeTrue();
        Match("панад").Should().BeTrue("поиск по названию работает как раньше");
        Match("ибупрофен").Should().BeFalse();
    }

    [Fact]
    public void Analogues_are_matched_strictly_by_inn_and_sorted_in_stock_first_then_by_price()
    {
        Pharmacy();
        PharmacyMetaStore.Set("a", new PharmacyInfo { Inn = "Парацетамол" });
        PharmacyMetaStore.Set("b", new PharmacyInfo { Inn = "парацетамол" });
        PharmacyMetaStore.Set("c", new PharmacyInfo { Inn = "парацетамол" });
        PharmacyMetaStore.Set("d", new PharmacyInfo { Inn = "ибупрофен" });
        var current = Tile("a", "Панадол");
        var catalog = new[]
        {
            current,
            Tile("b", "Парацетамол Эффект", qty: 4, price: "80.00 сом"),
            Tile("c", "Цефекон", qty: 0, price: "20.00 сом"),
            Tile("d", "Нурофен", qty: 9, price: "10.00 сом"),
            Tile("e", "Парацетамол без карточки", qty: 9, price: "10.00 сом"),
        };

        ProductAlternatives.ActiveSubstanceOf(current).Should().Be("парацетамол");
        var found = ProductAlternatives.FindByActiveSubstance(current, catalog);
        found.Select(x => x.Id).Should().Equal("b", "c");

        // без МНН у товара — пусто (мягкие правила «похожее название» здесь не применяются)
        ProductAlternatives.FindByActiveSubstance(Tile("e", "Парацетамол без карточки"), catalog).Should().BeEmpty();

        // обычная подмена при отсутствии товара теперь тоже берёт МНН из карточки
        ProductAlternatives.Find(current, catalog).Select(x => x.Product.Id).Should().Contain("b");
    }

    // ── справочник лекарств: места нет без признака ──

    [Fact]
    public void Drug_reference_is_hidden_without_the_server_flag()
    {
        ServerCapabilities.DrugReference.Should().Be("drug_reference");
        PharmacyProfile.DrugReferenceAvailable.Should().BeFalse("признака на сервере нет — из справочника ничего не показываем");
    }
}
