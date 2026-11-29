using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Labels;

/// <summary>2026-11-27 (владелец, фото программы Umag, страница «Печать»: «Видишь в Умаге как? Так же сделай»): «Быстрая печать» ценников и этикеток — настройки (вид «Этикетка/Ценник»,
/// размеры 57×38, 58×40, 40×30, 60×40, 30×20 и свой, рамка, цена, штрихкод, доп. штрихкод, название магазина, шрифт), шаблон по галочкам (что включено — то в сцене, всё внутри этикетки
/// и без наложений), «Массовое добавление» (штрихкоды с пробелами, переносами, запятыми; ненайденные — в сообщении), позиции для печати и список копий.</summary>
[Collection("LabelDesignLibrary")]
public sealed class QuickLabelsTests : IDisposable
{
    private readonly string? _saved = UserPreferences.Instance.QuickLabelsJson;

    public void Dispose() => UserPreferences.Instance.QuickLabelsJson = _saved;

    private static CatalogProductTileVm P(string id, string title, string? barcode, string price = "65.00 сом", params (string Code, string? Name, double Qty)[] alt) =>
        new(id, title, price, false)
        {
            Barcode = barcode,
            AlternateBarcodeVariants = alt.Length == 0 ? null : alt.Select(a => new AlternateBarcodeVariant { Barcode = a.Code, Name = a.Name, Quantity = a.Qty }).ToList(),
        };

    private static QuickLabelProfile Profile(double w = 57, double h = 38, bool frame = false, bool price = true, bool barcode = true, bool store = false, double font = 0) =>
        new() { WidthMm = w, HeightMm = h, Frame = frame, Price = price, Barcode = barcode, Store = store, FontSize = font };

    private static IEnumerable<(string Name, LabelElementLayout E)> Enabled(LabelTemplate t)
    {
        if (t.StoreName.Enabled) yield return ("store", t.StoreName);
        if (t.Barcode.Enabled) yield return ("barcode", t.Barcode);
        if (t.ProductName.Enabled) yield return ("name", t.ProductName);
        if (t.Price.Enabled) yield return ("price", t.Price);
    }

    // ------------------------------------------------------------------ размеры и профили

    [Fact]
    public void SizePresets_AreTheFiveRequiredOnes()
    {
        QuickLabelPlan.SizePresets.Should().Equal((57d, 38d), (58d, 40d), (40d, 30d), (60d, 40d), (30d, 20d));
        QuickLabelPlan.PresetIndex(57, 38).Should().Be(0);
        QuickLabelPlan.PresetIndex(30, 20).Should().Be(4);
        QuickLabelPlan.PresetIndex(50, 30).Should().Be(-1, "свой размер");
    }

    [Fact]
    public void Defaults_TagLikeUmag_LabelWithoutPriceAndFrame()
    {
        var s = QuickLabelSettings.CreateDefault();
        s.Kind.Should().Be(QuickLabelKind.Tag);
        (s.Tag.Frame, s.Tag.Price, s.Tag.Barcode, s.Tag.Store, s.Tag.WidthMm, s.Tag.HeightMm).Should().Be((true, true, true, true, 57d, 38d));
        (s.Label.Frame, s.Label.Price, s.Label.Barcode, s.Label.WidthMm, s.Label.HeightMm).Should().Be((false, false, true, 40d, 30d));
        s.Active.Should().BeSameAs(s.Tag);
        s.Kind = QuickLabelKind.Label;
        s.Active.Should().BeSameAs(s.Label);
    }

    [Fact]
    public void Settings_Json_RoundTrips_AndBadInputGivesDefaults()
    {
        var s = QuickLabelSettings.CreateDefault();
        s.Kind = QuickLabelKind.Label;
        s.Label.ExtraBarcode = true;
        s.Label.FontSize = 14;
        s.Label.WidthMm = 60;
        s.Label.HeightMm = 40;
        var back = QuickLabelSettings.Parse(s.ToJson());
        back.Kind.Should().Be(QuickLabelKind.Label);
        (back.Label.ExtraBarcode, back.Label.FontSize, back.Label.WidthMm, back.Label.HeightMm).Should().Be((true, 14d, 60d, 40d));
        back.Tag.Frame.Should().BeTrue("второй профиль не потерялся");

        foreach (var bad in new[] { null, "", "   ", "{not json", "[]", "null" })
            QuickLabelSettings.Parse(bad).Tag.WidthMm.Should().Be(57, $"«{bad}» — настройки по умолчанию");
        QuickLabelSettings.Parse(new string('x', 20000)).Kind.Should().Be(QuickLabelKind.Tag);
    }

    [Fact]
    public void OldFileWithoutFields_ReadsWithDefaults_AndOutOfRangeValuesAreClamped()
    {
        var s = QuickLabelSettings.Parse("{\"Kind\":1,\"Label\":{\"WidthMm\":9999,\"HeightMm\":-5,\"FontSize\":500}}");
        s.Kind.Should().Be(QuickLabelKind.Label);
        s.Label.WidthMm.Should().Be(QuickLabelPlan.MaxWidthMm);
        s.Label.HeightMm.Should().Be(QuickLabelPlan.MinHeightMm);
        s.Label.FontSize.Should().Be(QuickLabelPlan.MaxFontSize);
        s.Label.Barcode.Should().BeTrue("поля нет в файле — значение по умолчанию");
        s.Tag.HeightMm.Should().Be(38);
        QuickLabelSettings.Parse("{\"Kind\":7}").Kind.Should().Be(QuickLabelKind.Tag);
    }

    [Fact]
    public void Store_SavesToUserPreferences_AndLoadsBack()
    {
        var s = QuickLabelSettings.CreateDefault();
        s.Kind = QuickLabelKind.Label;
        s.Label.Frame = true;
        QuickLabelSettingsStore.Save(s);
        UserPreferences.Instance.QuickLabelsJson.Should().NotBeNullOrWhiteSpace();
        var back = QuickLabelSettingsStore.Load();
        back.Kind.Should().Be(QuickLabelKind.Label);
        back.Label.Frame.Should().BeTrue();
    }

    [Fact]
    public void Setting_IsSharedThroughCloudSync_AndKeptInThePreferencesFile()
    {
        typeof(UserPreferences).GetProperty("QuickLabelsJson").Should().NotBeNull();
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? file = null;
        while (dir is not null && file is null)
        {
            var candidate = Path.Combine(dir.FullName, "NurMarketKassa.Infrastructure", "Services", "SettingsCloudSync.cs");
            if (File.Exists(candidate))
                file = candidate;
            dir = dir.Parent;
        }
        file.Should().NotBeNull();
        File.ReadAllText(file!).Should().Contain("\"QuickLabelsJson\"");
        var save = File.ReadAllText(Path.Combine(Path.GetDirectoryName(file)!, "UserPreferences.Save.cs"));
        save.Should().Contain("QuickLabelsJson = QuickLabelsJson");
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(file)!, "UserPreferences.Load.cs")).Should().Contain("fromFile.QuickLabelsJson");
    }

    // ------------------------------------------------------------------ шрифт

    [Theory]
    [InlineData(57, 38, 14)]
    [InlineData(58, 40, 15)]
    [InlineData(40, 30, 10)]
    [InlineData(60, 40, 15)]
    [InlineData(30, 20, 7)]
    public void AutoFontSize_FollowsTheLabelSize(double w, double h, double expected)
    {
        QuickLabelPlan.DefaultFontSize(w, h).Should().Be(expected);
        QuickLabelPlan.EffectiveFontSize(Profile(w, h)).Should().Be(expected);
        QuickLabelPlan.EffectiveFontSize(Profile(w, h, font: 17)).Should().Be(17, "выбранный размер важнее «по размеру»");
    }

    [Fact]
    public void Font_GoesToNameAndPrice_StoreLineIsSmaller()
    {
        var t = QuickLabelPlan.BuildTemplate(Profile(font: 20, store: true));
        t.ProductName.FontSizePx.Should().Be(20);
        t.Price.FontSizePx.Should().Be(20);
        t.StoreName.FontSizePx.Should().BeLessThan(t.ProductName.FontSizePx!.Value).And.BeGreaterThanOrEqualTo(5);
        t.FontSizePx.Should().Be(0, "общего размера нет — размеры только у элементов");
        QuickLabelPlan.BuildTemplate(Profile(font: 0)).ProductName.FontSizePx.Should().Be(14, "«по размеру» 57×38");
    }

    // ------------------------------------------------------------------ галочки → элементы сцены

    [Fact]
    public void Checkboxes_TurnTemplateElementsAndSceneParts_OnAndOff()
    {
        var all = QuickLabelPlan.BuildTemplate(Profile(frame: true, store: true));
        (all.Frame, all.Barcode.Enabled, all.Price.Enabled, all.StoreName.Enabled, all.ProductName.Enabled).Should().Be((true, true, true, true, true));
        var scene = BarcodeLabelService.BuildLabelScene("Нитро ФИОЛЕТ", "4870145004807", "65,00 сом", all, storeName: "MARKET PLUS");
        scene.Items.OfType<LabelSceneBars>().Should().HaveCount(1, "штрихкод");
        scene.Items.OfType<LabelSceneRect>().Should().HaveCount(4, "сплошная рамка — четыре полосы");
        var texts = scene.Items.OfType<LabelSceneText>().Select(x => x.Text).ToList();
        texts.Should().Contain(new[] { "Нитро ФИОЛЕТ", "65,00 сом", "MARKET PLUS", "4870145004807" }, "название, цена, магазин сверху и цифры под штрихкодом");

        var bare = QuickLabelPlan.BuildTemplate(Profile(price: false, barcode: false));
        var bareScene = BarcodeLabelService.BuildLabelScene("Нитро ФИОЛЕТ", "4870145004807", "65,00 сом", bare, storeName: "MARKET PLUS");
        bareScene.Items.OfType<LabelSceneBars>().Should().BeEmpty("штрихкод выключен");
        bareScene.Items.OfType<LabelSceneRect>().Should().BeEmpty("рамки нет");
        var bareTexts = bareScene.Items.OfType<LabelSceneText>().Select(x => x.Text).ToList();
        bareTexts.Should().Equal("Нитро ФИОЛЕТ");
    }

    [Fact]
    public void StoreLine_IsPrintedOnlyWhenSwitchedOn_EvenIfTheStoreNameIsPassed()
    {
        var off = BarcodeLabelService.BuildLabelScene("Товар", "4870145004807", "10,00 сом", QuickLabelPlan.BuildTemplate(Profile(store: false)), storeName: "MARKET PLUS");
        off.Items.OfType<LabelSceneText>().Select(x => x.Text).Should().NotContain("MARKET PLUS");
        var on = BarcodeLabelService.BuildLabelScene("Товар", "4870145004807", "10,00 сом", QuickLabelPlan.BuildTemplate(Profile(store: true)), storeName: "MARKET PLUS");
        on.Items.OfType<LabelSceneText>().Select(x => x.Text).Should().Contain("MARKET PLUS");
    }

    [Theory]
    [InlineData(57, 38)]
    [InlineData(58, 40)]
    [InlineData(40, 30)]
    [InlineData(60, 40)]
    [InlineData(30, 20)]
    [InlineData(100, 70)]
    public void SizeSetsTheSceneSize(double w, double h)
    {
        var t = QuickLabelPlan.BuildTemplate(Profile(w, h));
        (t.WidthMm, t.HeightMm).Should().Be((w, h));
        var scene = BarcodeLabelService.BuildLabelScene("Товар", "4870145004807", "10,00 сом", t);
        scene.WidthPx.Should().Be((int)(w / 25.4 * 203));
        scene.HeightPx.Should().Be((int)(h / 25.4 * 203));
    }

    [Fact]
    public void BasisIsNotChanged_AndDesignerExtrasAreNotCarriedOver()
    {
        var basis = new LabelTemplate { FontFamily = "Tahoma", BarcodeFormat = LabelBarcodeFormat.Code128, PriceCurrencyText = "KGS", WidthMm = 100, HeightMm = 70 };
        basis.Extras.Add(new LabelCustomElement { Kind = LabelExtraKind.Line, Enabled = true });
        var t = QuickLabelPlan.BuildTemplate(Profile(), basis);
        (t.FontFamily, t.BarcodeFormat, t.PriceCurrencyText).Should().Be(("Tahoma", LabelBarcodeFormat.Code128, "KGS"), "технические поля — из шаблона кассы");
        t.Extras.Should().BeEmpty("своих элементов редактора в быстрой печати нет — раскладку задают галочки");
        (basis.WidthMm, basis.HeightMm, basis.Extras.Count).Should().Be((100d, 70d, 1), "исходный шаблон не менялся");
    }

    // ------------------------------------------------------------------ раскладка: внутри этикетки, сверху вниз, без наложений

    [Theory]
    [InlineData(57, 38)]
    [InlineData(58, 40)]
    [InlineData(40, 30)]
    [InlineData(60, 40)]
    [InlineData(30, 20)]
    public void Layout_AllCombinations_StayInsideAndDoNotOverlap(double w, double h)
    {
        foreach (var frame in new[] { false, true })
        foreach (var price in new[] { false, true })
        foreach (var barcode in new[] { false, true })
        foreach (var store in new[] { false, true })
        foreach (var font in new[] { 0d, 8, 12, 20 })
        {
            var t = QuickLabelPlan.BuildTemplate(Profile(w, h, frame, price, barcode, store, font));
            var items = Enabled(t).ToList();
            var tag = $"{w}x{h} frame={frame} price={price} barcode={barcode} store={store} font={font}";
            var minGap = frame ? LabelFrameSpec.From(t).KeepOutMm : 0;
            foreach (var (name, e) in items)
            {
                e.XMm.Should().BeGreaterThanOrEqualTo(minGap - 0.01, $"{name} не за левым краем/рамкой ({tag})");
                e.YMm.Should().BeGreaterThanOrEqualTo(minGap - 0.01, $"{name} не за верхним краем/рамкой ({tag})");
                (e.XMm + e.WidthMm).Should().BeLessThanOrEqualTo(w - minGap + 0.02, $"{name} не за правым краем/рамкой ({tag})");
                (e.YMm + e.HeightMm).Should().BeLessThanOrEqualTo(h - minGap + 0.02, $"{name} не за нижним краем/рамкой ({tag})");
                e.WidthMm.Should().BeGreaterThan(0);
                e.HeightMm.Should().BeGreaterThan(0);
            }
            for (var i = 1; i < items.Count; i++)
                (items[i - 1].E.YMm + items[i - 1].E.HeightMm).Should().BeLessThanOrEqualTo(items[i].E.YMm + 0.01, $"{items[i - 1].Name} выше {items[i].Name} и не налезает ({tag})");
        }
    }

    [Fact]
    public void Layout_OrderIsStoreBarcodeNamePrice_LikeTheXprinterLabel()
    {
        var t = QuickLabelPlan.BuildTemplate(Profile(57, 38, store: true));
        t.StoreName.YMm.Should().BeLessThan(t.Barcode.YMm);
        t.Barcode.YMm.Should().BeLessThan(t.ProductName.YMm);
        t.ProductName.YMm.Should().BeLessThan(t.Price.YMm);
        t.ProductName.HeightMm.Should().BeGreaterThan(t.StoreName.HeightMm, "название — до двух строк");
        t.Barcode.HeightMm.Should().BeGreaterThanOrEqualTo(6, "штрихкод читается");
    }

    [Fact]
    public void Frame_PushesContentAwayFromTheEdge()
    {
        var noFrame = QuickLabelPlan.BuildTemplate(Profile(frame: false));
        var framed = QuickLabelPlan.BuildTemplate(Profile(frame: true));
        framed.ProductName.XMm.Should().BeGreaterThanOrEqualTo(LabelFrameSpec.From(framed).KeepOutMm, "содержимое не ближе рамки с зазором");
        framed.ProductName.XMm.Should().BeGreaterThanOrEqualTo(noFrame.ProductName.XMm);
        var thick = QuickLabelPlan.BuildTemplate(Profile(frame: true));
        thick.FrameThicknessMm = 2;
        LabelFrameSpec.From(thick).KeepOutMm.Should().BeGreaterThan(1.2, "толстая рамка отодвигает содержимое сильнее поля 1,2 мм");
    }

    [Fact]
    public void TooBigFont_IsReportedAsTextOverflow_OnThePreview()
    {
        var ok = QuickLabelPlan.BuildTemplate(Profile(57, 38, font: 0));
        BarcodeLabelService.HasTextOverflow("Нитро ФИОЛЕТ", "65,00 сом", ok).Should().BeFalse("обычный шрифт по размеру помещается");
        var huge = QuickLabelPlan.BuildTemplate(Profile(30, 20, font: 30));
        BarcodeLabelService.HasTextOverflow("Нитро ФИОЛЕТ мягкий большой", "650,00 сом", huge).Should().BeTrue("слишком крупный шрифт на маленькой этикетке — предупреждение");
    }

    // ------------------------------------------------------------------ массовое добавление

    [Fact]
    public void ParseBarcodes_SplitsBySpacesNewlinesCommasSemicolonsAndTabs()
    {
        var text = " 4870145004807, 4600000000011;4600000000028\r\n\r\n4600000000035\t4600000000042 ,,  \n";
        QuickLabelPlan.ParseBarcodes(text).Select(x => x.Code).Should().Equal("4870145004807", "4600000000011", "4600000000028", "4600000000035", "4600000000042");
    }

    [Fact]
    public void ParseBarcodes_RepeatedCodeMeansMoreCopies_AndOrderIsKept()
    {
        var r = QuickLabelPlan.ParseBarcodes("111\n222\n111\n111 222 333");
        r.Should().Equal(("111", 3), ("222", 2), ("333", 1));
    }

    [Fact]
    public void ParseBarcodes_EmptyAndGarbage_GiveNothing()
    {
        QuickLabelPlan.ParseBarcodes(null).Should().BeEmpty();
        QuickLabelPlan.ParseBarcodes("").Should().BeEmpty();
        QuickLabelPlan.ParseBarcodes(" \r\n , ; \t ").Should().BeEmpty();
        QuickLabelPlan.ParseBarcodes("\u0001\u0002 123").Select(x => x.Code).Should().Equal(new[] { "123" }, "управляющие символы со сканера убираются");
    }

    [Fact]
    public void ResolveBarcodes_FoundAndUnknown_CopiesPerProductTimesRepeats()
    {
        var milk = P("p1", "Молоко", "4600000000011");
        var known = new Dictionary<string, CatalogProductTileVm> { ["4600000000011"] = milk };
        var codes = QuickLabelPlan.ParseBarcodes("4600000000011 999 4600000000011 888");
        var r = QuickLabelPlan.ResolveBarcodes(codes, c => known.TryGetValue(c, out var p) ? (p, null) : null, 3);
        r.Found.Should().ContainSingle();
        r.Found[0].Product.Should().BeSameAs(milk);
        r.Found[0].Copies.Should().Be(6, "3 копии на товар × 2 раза в списке");
        r.Unknown.Should().Equal("999", "888");
    }

    [Fact]
    public void ResolveBarcodes_LookupFailureCountsAsUnknown_AndCopiesAreCapped()
    {
        var r = QuickLabelPlan.ResolveBarcodes(new[] { ("1", 1), ("2", 60) }, c => c == "1" ? throw new InvalidOperationException("база занята") : (P("p", "Товар", "2"), null), 5);
        r.Unknown.Should().Equal("1");
        r.Found.Single().Copies.Should().Be(QuickLabelPlan.MaxCopies, "не больше 99");
    }

    [Fact]
    public void UnknownMessage_NamesCodesAndCount_LongListIsShortened()
    {
        QuickLabelPlan.UnknownMessage(Array.Empty<string>()).Should().BeEmpty();
        var small = QuickLabelPlan.UnknownMessage(new[] { "111", "222" });
        small.Should().Contain("111").And.Contain("222").And.Contain("2");
        var many = QuickLabelPlan.UnknownMessage(Enumerable.Range(1, 12).Select(i => "code" + i).ToList());
        many.Should().Contain("code1").And.Contain("code5").And.NotContain("code6").And.Contain("+7").And.Contain("12");
    }

    // ------------------------------------------------------------------ позиции для печати

    [Fact]
    public void BuildItems_MainBarcodeOnly_ByDefault()
    {
        var p = P("p1", "Вода", "4600000000011", "50.00 сом", ("4600000000028", "Упаковка 6", 6));
        var items = QuickLabelPlan.BuildItems(new[] { new QuickEntry(p, null, 3) }, includeExtra: false);
        items.Should().ContainSingle();
        (items[0].Barcode, items[0].Copies, items[0].VariantText).Should().Be(("4600000000011", 3, null));
    }

    [Fact]
    public void BuildItems_ExtraBarcodeSwitch_AddsALabelForEachAdditionalCode()
    {
        var p = P("p1", "Вода", "4600000000011", "50.00 сом", ("4600000000028", "Упаковка", 6), ("4600000000035", null, 0), ("4600000000011", "дубль основного", 1));
        var items = QuickLabelPlan.BuildItems(new[] { new QuickEntry(p, null, 2) }, includeExtra: true);
        items.Select(i => i.Barcode).Should().Equal("4600000000011", "4600000000028", "4600000000035");
        items.Select(i => i.Copies).Should().OnlyContain(c => c == 2);
        items[1].VariantText.Should().Be("Упаковка ×6", "подпись доп. штрихкода на этикетке");
        items[0].VariantText.Should().BeNull();
    }

    [Fact]
    public void BuildItems_ExplicitCode_PrintsOnlyThatCode_EvenWhenExtraIsOn()
    {
        var p = P("p1", "Вода", "4600000000011", "50.00 сом", ("4600000000028", "Упаковка", 6));
        var items = QuickLabelPlan.BuildItems(new[] { new QuickEntry(p, "4600000000028", 1) }, includeExtra: true);
        items.Should().ContainSingle().Which.Barcode.Should().Be("4600000000028");
        QuickLabelPlan.BuildItems(new[] { new QuickEntry(p, "9990000000001", 1) }, includeExtra: false).Single().Barcode.Should().Be("9990000000001", "код не из карточки (скан) — как есть");
    }

    [Fact]
    public void BuildItems_ProductWithoutBarcode_IsKeptWithoutCode_AndCopiesAreClamped()
    {
        var p = P("p1", "Хлеб", null);
        var items = QuickLabelPlan.BuildItems(new[] { new QuickEntry(p, null, 500) }, includeExtra: true);
        items.Should().ContainSingle();
        items[0].Barcode.Should().BeNull();
        items[0].Copies.Should().Be(99);
    }

    [Fact]
    public void BuildItems_NoMainBarcode_UsesTheFirstAdditionalOne()
    {
        var p = P("p1", "Сок", null, "70.00 сом", ("4600000000028", "Бутылка", 1));
        QuickLabelPlan.BuildItems(new[] { new QuickEntry(p, null, 1) }, false).Single().Barcode.Should().Be("4600000000028");
    }

    // ------------------------------------------------------------------ список

    [Fact]
    public void List_SameProductAndCode_SumsCopies_UpTo99_DifferentCodeIsAnotherRow()
    {
        var list = new QuickLabelList();
        var p = P("p1", "Вода", "1");
        list.Add(p, null, 3);
        list.Add(p, " ", 4).Copies.Should().Be(7, "пустой код = основной");
        list.Add(p, "2", 1);
        list.Items.Should().HaveCount(2);
        list.Add(p, null, 95).Copies.Should().Be(99);
        list.TotalCopies.Should().Be(100);
        list.Remove(list.Items[1]).Should().BeTrue();
        list.Clear();
        list.Items.Should().BeEmpty();
        new QuickEntry(p, null, 0).Copies.Should().Be(1, "копия не меньше одной");
    }

    [Fact]
    public void Settings_AreSerializableByPlainJson_WithoutExtraTypes()
    {
        var json = QuickLabelSettings.CreateDefault().ToJson();
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.TryGetProperty("Tag", out var tag).Should().BeTrue();
        tag.TryGetProperty("Frame", out _).Should().BeTrue();
        System.Text.Encoding.UTF8.GetByteCount(json).Should().BeLessThan(QuickLabelSettings.MaxJsonBytes);
        doc.RootElement.TryGetProperty("Active", out _).Should().BeFalse("вычисляемое свойство не хранится");
    }
}
