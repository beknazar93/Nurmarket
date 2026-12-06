using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Core.Domain;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Tests.Basket;

namespace NurMarketKassa.Tests.Labels;

[CollectionDefinition("PluShelfTagSerial", DisableParallelization = true)]
public sealed class PluShelfTagSerial { }

/// <summary>2026-12-04 (владелец: «добавь возможность добавить плу весовых товаров в штрих коды и ценники»): внутренний штрихкод ценника весового товара (29 + PLU + 00000),
/// его разбор и скан в кассе, полоса «ПЛУ» на этикетках и ценниках; старые шаблоны и настройки не меняются. Образцы PNG — %TEMP%\nurmarket-tests\plu_tags.
/// Запускать только tools/qa/test-safe.ps1.</summary>
[Collection("PluShelfTagSerial")]
public sealed class PluShelfTagTests : IDisposable
{
    private readonly LocalProductRepository _repo = LocalProductRepository.Instance;
    private readonly List<CatalogProductTileVm> _savedCatalog = CatalogCacheService.Products.ToList();
    private readonly string _savedLayout = WeightBarcodeParser.Layout;
    private readonly IReadOnlyList<WeightBarcodeCustomLayout> _savedCustom = WeightBarcodeParser.CustomLayouts;

    public PluShelfTagTests()
    {
        WeightBarcodeParser.CustomLayouts = Array.Empty<WeightBarcodeCustomLayout>();
        WeightBarcodeParser.Layout = "plu";
        _repo.EnsureSchema();
        _repo.ClearAll();
        CatalogCacheService.Products.Clear();
    }

    public void Dispose()
    {
        _repo.ClearAll();
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_savedCatalog);
        WeightBarcodeParser.Layout = _savedLayout;
        WeightBarcodeParser.CustomLayouts = _savedCustom;
    }

    private static CatalogProductTileVm Apples(int? plu = 12, string? barcode = null) =>
        new("plu-apples", "Яблоки Голден", "120.00 сом", true) { Plu = plu, Barcode = barcode, Unit = "кг" };

    private static CatalogProductTileVm Water() => new("plu-water", "Вода 0,5 л", "30.00 сом", false) { Plu = 13, Barcode = "4600000000011", Unit = "шт" };

    private static bool Ean13Ok(string code)
    {
        var sum = 0;
        for (var i = 0; i < 12; i++)
            sum += (code[i] - '0') * (i % 2 == 0 ? 1 : 3);
        return code[12] - '0' == (10 - sum % 10) % 10;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    [InlineData(4011)]
    [InlineData(99999)]
    public void Shelf_barcode_is_13_digits_with_zero_value_and_right_check_digit(int plu)
    {
        var code = PluShelfBarcode.Build(plu)!;

        code.Should().HaveLength(13).And.StartWith("29" + plu.ToString("00000") + "00000");
        Ean13Ok(code).Should().BeTrue();
        PluShelfBarcode.TryParse(code, out var back).Should().BeTrue();
        back.Should().Be(plu);
    }

    [Theory]
    [InlineData("plu")]
    [InlineData("code")]
    public void Scale_parser_never_reads_the_shelf_barcode_as_zero_weight_or_amount(string layout)
    {
        WeightBarcodeParser.Layout = layout;
        foreach (var plu in new[] { 1, 12, 300, 99999 })
            WeightBarcodeParser.TryParse(PluShelfBarcode.Build(plu)!, out _).Should().BeFalse($"в коде нет веса и суммы ({layout}, ПЛУ {plu})");
    }

    [Fact]
    public void Foreign_codes_are_not_shelf_barcodes()
    {
        var good = PluShelfBarcode.Build(12)!;
        var wrongCheck = good[..12] + (char)('0' + (good[12] - '0' + 1) % 10);
        PluShelfBarcode.TryParse(wrongCheck, out _).Should().BeFalse("неверная контрольная цифра");
        PluShelfBarcode.TryParse("29" + "00012" + "01250" + "0", out _).Should().BeFalse("этикетка весов со значением");
        PluShelfBarcode.TryParse("4870145004807", out _).Should().BeFalse();
        PluShelfBarcode.TryParse(good[..12], out _).Should().BeFalse();
        PluShelfBarcode.TryParse(good + "0", out _).Should().BeFalse();
        PluShelfBarcode.TryParse(null, out _).Should().BeFalse();
        PluShelfBarcode.Build(0).Should().BeNull("нулевой ПЛУ не кодируется");
        PluShelfBarcode.Build(100000).Should().BeNull();
    }

    [Fact]
    public void Custom_scale_layout_on_prefix_29_switches_the_shelf_barcode_off()
    {
        var code = PluShelfBarcode.Build(12)!;
        WeightBarcodeParser.CustomLayouts = new[] { new WeightBarcodeCustomLayout("29", 4, true, WeightBarcodeValueKind.Amount) };

        PluShelfBarcode.PrefixAvailable.Should().BeFalse();
        PluShelfBarcode.Build(12).Should().BeNull();
        PluShelfBarcode.TryParse(code, out _).Should().BeFalse("префикс разбирают весы");
        PluLabels.ShelfBarcode(Apples(), new[] { Apples() }, out var problem).Should().BeNull();
        problem.Should().Contain("29");
    }

    [Fact]
    public void Shelf_barcode_is_refused_for_piece_goods_duplicates_and_real_barcodes()
    {
        var apples = Apples();
        PluLabels.ShelfBarcode(Water(), new[] { Water() }, out var problem).Should().BeNull("штучный товар");
        problem.Should().BeNull();
        PluLabels.ShelfBarcode(Apples(null), new[] { Apples(null) }, out problem).Should().BeNull("нет ПЛУ");
        problem.Should().BeNull();

        var pears = new CatalogProductTileVm("plu-pears", "Груши", "150.00 сом", true) { Plu = 12 };
        PluLabels.ShelfBarcode(apples, new[] { apples, pears }, out problem).Should().BeNull("один ПЛУ у двух товаров");
        problem.Should().Contain("12");

        var holder = new CatalogProductTileVm("plu-other", "Чужой", "10.00 сом", false) { Barcode = PluShelfBarcode.Build(12) };
        PluLabels.ShelfBarcode(apples, new[] { apples, holder }, out problem).Should().BeNull("такой код уже настоящий штрихкод");
        problem.Should().Contain(PluShelfBarcode.Build(12)!);

        PluLabels.ShelfBarcode(apples, new[] { apples, Water() }, out problem).Should().Be(PluShelfBarcode.Build(12));
        problem.Should().BeNull();
        apples.Barcode.Should().BeNull("в карточку товара код не записывается");
    }

    [Fact]
    public void Print_lists_get_the_shelf_barcode_only_when_asked_and_the_card_stays_untouched()
    {
        var apples = Apples(barcode: "2000000000015");
        CatalogCacheService.Products.Add(apples);
        CatalogCacheService.Products.Add(Water());
        var list = new QuickLabelList();
        list.Add(apples, null, 2);
        list.Add(CatalogCacheService.Products[1], null, 1);

        QuickLabelPlan.BuildItems(list.Items, false).Select(i => i.Barcode).Should().Equal("2000000000015", "4600000000011");
        QuickLabelPlan.BuildItems(list.Items, false, true).Select(i => (i.Barcode, i.Copies)).Should().Equal((PluShelfBarcode.Build(12), 2), ("4600000000011", 1));
        BarcodePrintCatalog.Choices(apples).Should().NotContain(c => c.IsPlu);
        BarcodePrintCatalog.Choices(apples, true)[0].Should().Match<BarcodeChoice>(c => c.IsPlu && c.Code == PluShelfBarcode.Build(12));
        BarcodePrintCatalog.Choices(Water(), true).Should().NotContain(c => c.IsPlu);
        apples.Barcode.Should().Be("2000000000015");
    }

    [Fact]
    public void Lookup_and_offline_cart_know_the_shelf_barcode_and_never_add_zero_weight()
    {
        CatalogCacheService.Products.Add(Apples());
        var code = PluShelfBarcode.Build(12)!;

        foreach (var allowWeight in new[] { true, false })
        {
            var hit = ProductCodeLookup.FindLocal(code, allowWeight);
            hit.Should().NotBeNull();
            hit!.Kind.Should().Be(ProductCodeLookup.HitKind.PluTag);
            hit.Product.Id.Should().Be("plu-apples");
        }
        ProductCodeLookup.FindWeightLabel(code).Should().BeNull("веса в коде нет");

        using var h = new BasketVmHarness();
        LocalCartService.TryAddByBarcode(h.Cart, code).Should().BeFalse("без окна взвешивания вес взять неоткуда");
        h.Cart.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Cashier_scan_of_the_shelf_barcode_opens_the_weighed_product()
    {
        CatalogCacheService.Products.Add(Apples());
        CatalogProductTileVm? opened = null;
        using var h = new BasketVmHarness(addProductFromCatalog: (p, _) => { opened = p; return Task.CompletedTask; });

        h.Vm.EnqueueBarcode(PluShelfBarcode.Build(12)!);

        var until = DateTime.UtcNow.AddSeconds(5);
        while (opened is null && DateTime.UtcNow < until)
            await Task.Delay(30);
        opened.Should().NotBeNull("обычный путь добавления: у весового товара откроется взвешивание");
        opened!.Id.Should().Be("plu-apples");
        h.Cart.Items.Should().BeEmpty();
        h.Prompts.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task Cashier_scan_does_not_guess_between_two_products_with_one_PLU()
    {
        CatalogCacheService.Products.Add(Apples());
        CatalogCacheService.Products.Add(new CatalogProductTileVm("plu-pears", "Груши", "150.00 сом", true) { Plu = 12 });
        var opened = 0;
        using var h = new BasketVmHarness(addProductFromCatalog: (_, _) => { opened++; return Task.CompletedTask; });

        h.Vm.EnqueueBarcode(PluShelfBarcode.Build(12)!);

        var until = DateTime.UtcNow.AddSeconds(5);
        while (h.Prompts.Errors.Count == 0 && DateTime.UtcNow < until)
            await Task.Delay(30);
        h.Prompts.Errors.Should().ContainSingle().Which.Should().Be(PluLabels.Duplicate(12));
        opened.Should().Be(0);
    }

    // ------------------------------------------------------------------ старые шаблоны не меняются

    [Fact]
    public void Existing_templates_and_quick_settings_are_unchanged_by_the_update()
    {
        var t = LabelTemplate.CreateDefault();
        t.PluBand.Should().BeFalse();
        var json = JsonSerializer.Serialize(t);
        json.Should().NotContain("PluBand").And.NotContain("pluBand");
        JsonSerializer.Deserialize<LabelTemplate>(json)!.PluBand.Should().BeFalse();
        JsonSerializer.Serialize(QuickLabelSettings.CreateDefault()).Should().NotContain("\"Plu").And.NotContain("\"plu");
        var quick = QuickLabelPlan.BuildTemplate(QuickLabelSettings.DefaultTag());
        quick.PluBand.Should().BeFalse();

        // даже у весового товара с ПЛУ, пока ничего не включено, картинка та же
        foreach (var template in new[] { t, quick })
        {
            var plain = BarcodeLabelService.BuildLabelScene("Яблоки Голден", "2000000000015", "120 сом", template);
            var copy = template.Clone();
            copy.Item = new LabelItemData(Plu: 12);
            var withPlu = BarcodeLabelService.BuildLabelScene("Яблоки Голден", "2000000000015", "120 сом", copy);
            withPlu.Items.Should().BeEquivalentTo(plain.Items, o => o.RespectingRuntimeTypes().WithStrictOrdering());
            PluLabels.WithBand(copy).Should().BeSameAs(copy);
        }
    }

    [Theory]
    [InlineData(58, 40)]
    [InlineData(57, 38)]
    [InlineData(40, 30)]
    [InlineData(30, 20)]
    [InlineData(80, 50)]
    public void Plu_band_fits_below_the_other_elements(double w, double h)
    {
        var profile = QuickLabelSettings.DefaultTag();
        profile.WidthMm = w;
        profile.HeightMm = h;
        profile.Plu = true;
        var template = QuickLabelPlan.BuildTemplate(profile);
        template.Item = new LabelItemData(Plu: 12);

        var banded = PluLabels.WithBand(template);

        banded.Should().NotBeSameAs(template);
        template.Extras.Should().BeEmpty("переданный шаблон не меняется");
        var band = banded.Extras.Single(e => e.Kind == LabelExtraKind.Plu);
        foreach (var e in new[] { banded.Barcode, banded.ProductName, banded.Price, banded.StoreName }.Where(e => e.Enabled))
            (e.YMm + e.HeightMm).Should().BeLessThanOrEqualTo(band.YMm + 0.01, $"{w}×{h}: полоса не накладывается");
        (band.YMm + band.HeightMm).Should().BeLessThanOrEqualTo(h + 0.01);
        var scene = BarcodeLabelService.BuildLabelScene("Яблоки Голден", PluShelfBarcode.Build(12)!, "120 сом", template);
        scene.Items.OfType<LabelSceneText>().Should().Contain(x => x.Text == PluLabels.Caption(12));

        var piece = QuickLabelPlan.BuildTemplate(profile);
        piece.Item = new LabelItemData();
        PluLabels.WithBand(piece).Should().BeSameAs(piece, "штучный товар печатается как раньше");
    }

    [Fact]
    public void Ready_price_tags_show_the_PLU_only_when_given()
    {
        var data = new PriceTagData("Яблоки Голден", PluShelfBarcode.Build(12), "120 сом");
        PriceTagService.BuildScene(PriceTagKind.WithBarcode, data, 58, 40).Items.OfType<LabelSceneText>().Should().NotContain(x => x.Text == PluLabels.Caption(12));

        var scene = PriceTagService.BuildScene(PriceTagKind.WithBarcode, data with { Plu = 12 }, 58, 40);
        var band = scene.Items.OfType<LabelSceneText>().Single(x => x.Text == PluLabels.Caption(12));
        scene.Items.OfType<LabelSceneText>().Where(x => x != band).Should().OnlyContain(x => x.Y + x.H <= band.Y + 0.5f);
    }

    [Fact]
    public void Sample_pictures_with_PLU()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "plu_tags");
        Directory.CreateDirectory(dir);
        var code = PluShelfBarcode.Build(12)!;

        void Quick(string file, double w, double h, bool frame, bool price)
        {
            var profile = QuickLabelSettings.DefaultTag();
            profile.WidthMm = w;
            profile.HeightMm = h;
            profile.Frame = frame;
            profile.Price = price;
            profile.Plu = true;
            profile.PluBarcode = true;
            var t = QuickLabelPlan.BuildTemplate(profile);
            t.Item = new LabelItemData(Plu: 12);
            using var bmp = BarcodeLabelService.GenerateLabelBitmap("Яблоки Голден", code, "120 сом/кг", t, null, "кг", "NurMarket");
            bmp.Save(Path.Combine(dir, file), ImageFormat.Png);
        }

        Quick("tag-58x40.png", 58, 40, true, true);
        Quick("tag-57x38.png", 57, 38, true, true);
        Quick("label-40x30.png", 40, 30, false, false);
        Quick("tag-80x50.png", 80, 50, true, true);
        using var ready = PriceTagService.GenerateBitmap(PriceTagKind.WithBarcode, new PriceTagData("Яблоки Голден", code, "120 сом", Plu: 12), 58, 40);
        ready.Save(Path.Combine(dir, "pricetag-barcode-58x40.png"), ImageFormat.Png);
        using var colored = PriceTagService.GenerateBitmap(PriceTagKind.PromotionalColored, new PriceTagData("Яблоки Голден", code, "99 сом", "120 сом", "-18%", Plu: 12), 80, 50);
        colored.Save(Path.Combine(dir, "pricetag-promo-80x50.png"), ImageFormat.Png);

        Directory.GetFiles(dir, "*.png").Length.Should().BeGreaterThanOrEqualTo(6);
    }
}
