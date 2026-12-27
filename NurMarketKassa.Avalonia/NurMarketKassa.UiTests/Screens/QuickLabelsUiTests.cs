using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-27 (владелец, фото программы Umag, страница «Печать»: «Видишь в Умаге как? Так же сделай»): «Быстрая печать» — режим по умолчанию вкладки «Ценники и штрихкоды».
/// Проверки на настоящих окнах (Avalonia.Headless): вид как у Умага (кнопка «Печать», «Этикетка / Ценник», «Общая настройка», «Добавление товаров», предпросмотр), живой предпросмотр
/// меняется сразу, «Массовое добавление» и поиск, позиции из приёмки попадают в список, печать идёт тем же шаблоном, настройки запоминаются, поля не налезают и не уходят за край на
/// 800×600, 1024×600 и 1366×768 (ru, ky, uz), цели нажатия не ниже 40 px. Снимки для глаз: %TEMP%\nurmarket-tests\ui-actual\quick-*.png.</summary>
[Collection("UiScenarios")]
public sealed class QuickLabelsUiTests : IDisposable
{
    private readonly bool _savedUnlocked = UserPreferences.Instance.BulkPriceTagUnlocked;
    private readonly bool _savedEditorUnlocked = UserPreferences.Instance.LabelEditorUnlocked; // 2026-12-27: AdvancedEditorButton… ставит ключ редактора — не оставлять его следующим классам
    private readonly string? _savedQuick = UserPreferences.Instance.QuickLabelsJson;
    private readonly string? _savedPrinterPath = UserPreferences.Instance.LabelPrinterDevicePath;
    private readonly string? _savedStore = UserPreferences.Instance.StoreName;
    private readonly Func<LabelPrintRequest, LabelPrintResult>? _savedThermal = BarcodePrintView.ThermalPrintOverride;
    private readonly Func<IReadOnlyList<DiscoveredPrinter>>? _savedPrinters = BarcodePrintView.PrinterListOverride;
    private readonly Func<string, Task<bool>>? _savedConfirm = BarcodePrintView.ConfirmOverride;
    private List<CatalogProductTileVm>? _savedProducts;

    public QuickLabelsUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        UserPreferences.Instance.QuickLabelsJson = "{\"TemplateId\":\"quick\"}"; // 2026-12-07: «Быстрая по галочкам»; рабочий шаблон соседнего теста не должен менять умолчание
    }

    public void Dispose()
    {
        UserPreferences.Instance.BulkPriceTagUnlocked = _savedUnlocked;
        // 2026-12-27: без этого ключ редактора этикеток оставался включён до конца прогона, и в ReceivingCompactTariffUiTests / WarehouseToolsLockUiTests
        // на «Старте» без модулей «Ценники» и «Штрихкоды» были открыты (PaidTools: WhBarcodes открывает и LabelEditorUnlocked).
        UserPreferences.Instance.LabelEditorUnlocked = _savedEditorUnlocked;
        UserPreferences.Instance.QuickLabelsJson = _savedQuick;
        UserPreferences.Instance.LabelPrinterDevicePath = _savedPrinterPath;
        UserPreferences.Instance.StoreName = _savedStore!;
        BarcodePrintView.ThermalPrintOverride = _savedThermal;
        BarcodePrintView.PrinterListOverride = _savedPrinters;
        BarcodePrintView.ConfirmOverride = _savedConfirm;
        if (_savedProducts != null)
        {
            CatalogCacheService.Products.Clear();
            CatalogCacheService.Products.AddRange(_savedProducts);
        }
    }

    public static IEnumerable<object[]> SizesAndLanguages() =>
        new (int W, int H)[] { (800, 600), (1024, 600), (1366, 768) }
            .SelectMany(s => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }.Select(l => new object[] { s.W, s.H, l }));

    private void Seed(int count = 30)
    {
        _savedProducts ??= CatalogCacheService.Products.ToList();
        CatalogCacheService.Products.Clear();
        for (var i = 0; i < count; i++)
            CatalogCacheService.Products.Add(new CatalogProductTileVm("q" + i, i == 0 ? "Нитро ФИОЛЕТ" : $"Молоко номер {i} длинное название для проверки", (65 + i) + ".00 сом", false)
            {
                Barcode = i % 10 == 9 ? null : (4870145000000L + i).ToString(),
                Article = "A" + i,
                Unit = "шт",
                Quantity = 5,
                Category = "Категория " + i % 4,
            });
    }

    private (BarcodePrintSectionWindow Window, QuickLabelsView Quick) Open(int w, int h, AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        UserPreferences.Instance.BulkPriceTagUnlocked = true;
        Seed();
        BarcodePrintView.PrinterListOverride = () => [new DiscoveredPrinter("Тестовый принтер", "TEST-PRN")];
        UserPreferences.Instance.LabelPrinterDevicePath = "TEST-PRN";
        var window = new BarcodePrintSectionWindow(LabelsHubMode.Quick) { SizeToContent = SizeToContent.Manual, Width = w, Height = h };
        window.Show();
        UiShot.Settle(8, 40);
        return (window, window.Hub.Quick);
    }

    private static void SaveShot(Window window, string name, int w, int h)
    {
        using var shot = UiShot.Render(window, new UiSize(w, h));
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, name + ".png"), data.ToArray());
    }

    private static string PreviewHash(QuickLabelsView quick, int index = 0)
    {
        var image = (Image)quick.PreviewStrip.Children.OfType<Border>().ElementAt(index).Child!;
        using var ms = new MemoryStream();
        ((Bitmap)image.Source!).Save(ms);
        return Convert.ToHexString(SHA1.HashData(ms.ToArray()));
    }

    private static T ByName<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static bool Shown(Visual v)
    {
        for (Visual? cur = v; cur is not null; cur = cur.GetVisualParent())
            if (!cur.IsVisible || cur.Opacity <= 0.01)
                return false;
        return v.Bounds.Width > 0 && v.Bounds.Height > 0;
    }

    private static Rect? RectIn(Visual v, Visual root) => v.TranslatePoint(default, root) is { } p ? new Rect(p, v.Bounds.Size) : null;

    private static bool IsInteractive(Visual v) => v is Button or CheckBox or ComboBox or NumericUpDown or TextBox or Slider;

    /// <summary>Видимые органы управления «Быстрой печати» (без вложенных в другие: кнопки внутри поля числа и т. п.) и их видимая часть (за вычетом прокрутки).</summary>
    private static List<(Control C, Rect Full, Rect Visible)> Controls(Window window, QuickLabelsView quick)
    {
        var scroll = quick.GetVisualDescendants().OfType<ScrollViewer>().First();
        var viewport = RectIn(scroll, window)!.Value;
        var result = new List<(Control, Rect, Rect)>();
        foreach (var c in quick.GetVisualDescendants().OfType<Control>().Where(c => IsInteractive(c) && Shown(c) && !c.GetVisualAncestors().Any(IsInteractive)))
        {
            var full = RectIn(c, window)!.Value;
            var inScroll = c.GetVisualAncestors().Contains(scroll);
            var vis = inScroll ? full.Intersect(viewport) : full;
            result.Add((c, full, vis));
        }
        return result;
    }

    private static string Desc(Control c) => c.GetType().Name + (string.IsNullOrEmpty(c.Name) ? "" : "#" + c.Name) + "«" + (Avalonia.Automation.AutomationProperties.GetName(c) ?? UiDrive.TextOf(c) ?? "") + "»";

    private static string Mode(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "Басуу", AppLanguage.Uzbek => "Chop etish", _ => "Печать" }; // 2026-12-03: один вход «Печать»
    private static string Adding(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "Товар кошуу", AppLanguage.Uzbek => "Mahsulot qo'shish", _ => "Добавление товаров" };
    private static string Settings(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "Баа белгисин жалпы жөндөө", AppLanguage.Uzbek => "Narx yorlig'ining umumiy sozlamasi", _ => "Общая настройка ценника" };

    // ------------------------------------------------------------------ вид, раскладка, цели нажатия

    [AvaloniaTheory]
    [MemberData(nameof(SizesAndLanguages))]
    public async Task Quick_HasTheUmagLayout_FitsTheWindow_NothingOverlaps_TouchSizes(int w, int h, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        var (window, quick) = Open(w, h, lang);
        try
        {
            window.Hub.Mode.Should().Be(LabelsHubMode.Quick);
            var all = UiDrive.AllText(window);
            all.Should().Contain(Mode(lang), "режим «Печать» на полосе режимов");
            all.Should().Contain(Settings(lang)).And.Contain(Adding(lang));
            quick.PrintButton.IsEffectivelyVisible.Should().BeTrue();
            quick.PrintButton.Bounds.Height.Should().BeGreaterThanOrEqualTo(44, "«Печать» — вверху, цель нажатия не ниже 44 px");
            RectIn(quick.PrintButton, window)!.Value.Top.Should().BeLessThan(RectIn(quick, window)!.Value.Top + 80, "кнопка «Печать» в самом верху");
            quick.PreviewImages.Should().BeGreaterThanOrEqualTo(1, "предпросмотр (образец, пока список пуст)");
            quick.PreviewStrip.Children.OfType<Border>().First().Bounds.Width.Should().BeApproximately(57 * 4.5, 1, "образец 57×38 мм в масштабе");

            var controls = Controls(window, quick);
            controls.Count.Should().BeGreaterThan(12);
            foreach (var (c, full, vis) in controls)
            {
                full.Right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 1, $"{Desc(c)} не уходит за правый край ({w}x{h} {lang})");
                full.Left.Should().BeGreaterThanOrEqualTo(-1, $"{Desc(c)} не уходит за левый край");
                if (vis.Height > 0)
                    full.Height.Should().BeGreaterThanOrEqualTo(40, $"{Desc(c)} — цель нажатия не ниже 40 px ({w}x{h} {lang})");
            }
            for (var i = 0; i < controls.Count; i++)
                for (var j = i + 1; j < controls.Count; j++)
                {
                    var inter = controls[i].Visible.Intersect(controls[j].Visible);
                    var overlap = inter.Width > 2 && inter.Height > 2;
                    overlap.Should().BeFalse($"{Desc(controls[i].C)} и {Desc(controls[j].C)} не налезают друг на друга ({w}x{h} {lang})");
                }
            FormFieldsOverlapUiTests.FindViolations(window, "quick").Select(v => v.Detail).Should().BeEmpty($"поля формы не налезают ({w}x{h} {lang})");
            SaveShot(window, $"quick-{(lang == AppLanguage.Kyrgyz ? "ky" : lang == AppLanguage.Uzbek ? "uz" : "ru")}-{w}x{h}", w, h);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(800, 600, AppLanguage.Kyrgyz)]
    [InlineData(1024, 600, AppLanguage.Uzbek)]
    [InlineData(1366, 768, AppLanguage.Russian)]
    public async Task Quick_WithAListOfProducts_RowsDoNotOverlap_AndNothingLeavesTheWindow(int w, int h, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        var (window, quick) = Open(w, h, lang);
        try
        {
            quick.BulkAdd(string.Join(" ", Enumerable.Range(0, 6).Select(i => 4870145000000L + i)));
            UiShot.Settle(8, 40);
            quick.Entries.Should().HaveCount(6);
            var controls = Controls(window, quick);
            foreach (var (c, full, _) in controls)
                full.Right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 1, $"{Desc(c)} не уходит за правый край");
            for (var i = 0; i < controls.Count; i++)
                for (var j = i + 1; j < controls.Count; j++)
                {
                    var inter = controls[i].Visible.Intersect(controls[j].Visible);
                    (inter.Width > 2 && inter.Height > 2).Should().BeFalse($"{Desc(controls[i].C)} и {Desc(controls[j].C)} не налезают ({w}x{h} {lang})");
                }
            FormFieldsOverlapUiTests.FindViolations(window, "quick-list").Select(v => v.Detail).Should().BeEmpty();
            quick.RefreshPreview(); // таймер задержки в Headless не тикает — обновляем напрямую
            quick.PreviewImages.Should().Be(4, "в предпросмотре первые четыре товара");
            SaveShot(window, $"quick-list-{(lang == AppLanguage.Kyrgyz ? "ky" : lang == AppLanguage.Uzbek ? "uz" : "ru")}-{w}x{h}", w, h);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ живой предпросмотр

    [AvaloniaFact]
    public async Task Preview_ChangesImmediately_WithEveryCheckboxSizeAndFont()
    {
        await TestHost.WarmAsync();
        var (window, quick) = Open(1366, 768, AppLanguage.Russian);
        try
        {
            var start = PreviewHash(quick);
            ByName<CheckBox>(quick, "QuickPrice").IsChecked = false;
            quick.RefreshPreview();
            var noPrice = PreviewHash(quick);
            noPrice.Should().NotBe(start, "«Цена» снята — цены на этикетке нет");
            ByName<CheckBox>(quick, "QuickPrice").IsChecked = true;
            quick.RefreshPreview();
            PreviewHash(quick).Should().Be(start, "вернули галочку — та же картинка");

            ByName<CheckBox>(quick, "QuickFrame").IsChecked = false;
            quick.RefreshPreview();
            var noFrame = PreviewHash(quick);
            noFrame.Should().NotBe(start, "рамки нет");
            ByName<CheckBox>(quick, "QuickFrame").IsChecked = true;

            ByName<CheckBox>(quick, "QuickBarcode").IsChecked = false;
            quick.RefreshPreview();
            PreviewHash(quick).Should().NotBe(start, "штрихкод снят");
            ByName<CheckBox>(quick, "QuickBarcode").IsChecked = true;

            ByName<CheckBox>(quick, "QuickStore").IsChecked = false;
            quick.RefreshPreview();
            PreviewHash(quick).Should().NotBe(start, "название магазина сверху снято");
            ByName<CheckBox>(quick, "QuickStore").IsChecked = true;

            var slider = ByName<Slider>(quick, "QuickFontSlider");
            slider.Value = 18;
            quick.RefreshPreview();
            PreviewHash(quick).Should().NotBe(start, "шрифт крупнее");
            quick.Settings.Active.FontSize.Should().Be(18);
            ByName<Button>(quick, "QuickFontAuto").IsEnabled.Should().BeTrue("можно вернуть «По размеру»");
            slider.Value = 12;

            var combo = ByName<ComboBox>(quick, "QuickSizeCombo");
            combo.SelectedIndex = 4; // 30×20
            quick.RefreshPreview();
            var image = (Image)quick.PreviewStrip.Children.OfType<Border>().First().Child!;
            image.Width.Should().BeApproximately(30 * 4.5, 0.01);
            image.Height.Should().BeApproximately(20 * 4.5, 0.01);
            (quick.Settings.Tag.WidthMm, quick.Settings.Tag.HeightMm).Should().Be((30d, 20d));
            ByName<NumericUpDown>(quick, "QuickWidth").Value.Should().Be(30);

            // свой размер: поля «ширина × высота»
            ByName<NumericUpDown>(quick, "QuickWidth").Value = 50;
            ByName<NumericUpDown>(quick, "QuickHeight").Value = 25;
            combo.SelectedIndex.Should().Be(5, "50×25 — не из списка: «Свой размер»");
            quick.RefreshPreview();
            ((Image)quick.PreviewStrip.Children.OfType<Border>().First().Child!).Width.Should().BeApproximately(50 * 4.5, 0.01);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Preview_FollowsARealMouseClickOnACheckbox()
    {
        await TestHost.WarmAsync();
        var (window, quick) = Open(1366, 768, AppLanguage.Russian);
        try
        {
            var start = PreviewHash(quick);
            var price = ByName<CheckBox>(quick, "QuickPrice");
            UiDrive.Click(window, price);
            price.IsChecked.Should().BeFalse();
            quick.Settings.Tag.Price.Should().BeFalse("клик сразу меняет настройку");
            quick.RefreshPreview(); // само обновление идёт по таймеру 120 мс (в Headless таймеры не тикают)
            PreviewHash(quick).Should().NotBe(start, "после клика картинка другая — без кнопки «Обновить»");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Preview_ShowsTheListProducts_AndWarnsAboutTextThatDoesNotFit()
    {
        await TestHost.WarmAsync();
        var (window, quick) = Open(1366, 768, AppLanguage.Russian);
        try
        {
            quick.AddProduct(CatalogCacheService.Products[0], null, 2);
            quick.AddProduct(CatalogCacheService.Products[1], null, 1);
            quick.RefreshPreview();
            quick.PreviewImages.Should().Be(2);
            quick.PreviewStrip.Children.OfType<Border>().Select(b => Avalonia.Automation.AutomationProperties.GetName(b)).Should().Equal("Нитро ФИОЛЕТ", CatalogCacheService.Products[1].Title);
            quick.PreviewWarningShown.Should().BeFalse();
            ByName<ComboBox>(quick, "QuickSizeCombo").SelectedIndex = 4;
            ByName<Slider>(quick, "QuickFontSlider").Value = 30;
            quick.RefreshPreview();
            quick.PreviewWarningShown.Should().BeTrue("шрифт 30 на этикетке 30×20 — текст не помещается, предупреждение");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ «Этикетка / Ценник»

    [AvaloniaFact]
    public async Task Kind_Switch_KeepsSeparateSettings_AndChangesTexts()
    {
        await TestHost.WarmAsync();
        var (window, quick) = Open(1366, 768, AppLanguage.Russian);
        try
        {
            quick.Settings.Kind.Should().Be(QuickLabelKind.Tag);
            UiDrive.AllText(window).Should().Contain("Общая настройка ценника");
            ByName<CheckBox>(quick, "QuickFrame").IsChecked.Should().BeTrue("ценник — как у Умага, с рамкой");
            ByName<CheckBox>(quick, "QuickPrice").IsChecked.Should().BeTrue();

            UiDrive.Click(window, ByName<Button>(quick, "QuickKindLabel"));
            UiShot.Settle(4, 30);
            quick.Settings.Kind.Should().Be(QuickLabelKind.Label);
            UiDrive.AllText(window).Should().Contain("Общая настройка этикетки");
            ByName<CheckBox>(quick, "QuickPrice").IsChecked.Should().BeFalse("у этикетки цены по умолчанию нет");
            ByName<CheckBox>(quick, "QuickFrame").IsChecked.Should().BeFalse();
            ByName<ComboBox>(quick, "QuickSizeCombo").SelectedIndex.Should().Be(2, "этикетка 40×30");
            ByName<Button>(quick, "QuickKindLabel").Classes.Should().Contain("active");

            ByName<CheckBox>(quick, "QuickExtraBarcode").IsChecked = true; // правка этикетки не трогает ценник
            UiDrive.Click(window, ByName<Button>(quick, "QuickKindTag"));
            UiShot.Settle(4, 30);
            ByName<CheckBox>(quick, "QuickExtraBarcode").IsChecked.Should().BeFalse("у ценника своя настройка");
            ByName<CheckBox>(quick, "QuickPrice").IsChecked.Should().BeTrue();
            ByName<ComboBox>(quick, "QuickSizeCombo").SelectedIndex.Should().Be(0, "ценник 57×38");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ добавление товаров

    [AvaloniaFact]
    public async Task BulkAdd_ParsesCodesWithSpacesNewlinesAndCommas_AndReportsUnknownOnes()
    {
        await TestHost.WarmAsync();
        var (window, quick) = Open(1366, 768, AppLanguage.Russian);
        try
        {
            ByName<NumericUpDown>(quick, "QuickCopies").Value = 2;
            quick.BulkBox.Text = "4870145000000, 4870145000001\n4870145000002 ;  9999999999999\r\n   1234567  4870145000001";
            UiDrive.Click(window, ByName<Button>(quick, "QuickBulkAdd"));
            UiShot.Settle(6, 40);
            quick.Entries.Select(e => e.Product.Id).Should().Equal("q0", "q1", "q2");
            quick.Entries.Select(e => e.Copies).Should().Equal(new[] { 2, 4, 2 }, "повтор кода — ещё одно «по 2»");
            quick.StatusText.Should().Contain("9999999999999").And.Contain("1234567").And.Contain("Не найдено");
            quick.BulkBox.Text.Should().Contain("9999999999999", "в поле остались только ненайденные коды").And.NotContain("4870145000000");
            UiDrive.AllText(window).Should().Contain("В печать: 3 товаров, этикеток: 8");
            quick.PreviewImages.Should().Be(3);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Search_ByNameAndBarcode_ShowsResults_AndAClickAddsTheProduct()
    {
        await TestHost.WarmAsync();
        var (window, quick) = Open(1366, 768, AppLanguage.Russian);
        try
        {
            UiDrive.Type(window, quick.SearchBox, "Нитро");
            UiShot.Settle(8, 60);
            // 2026-12-05 (нестабильный прогон: «нет такой кнопки»): поиск отложенный — на нагруженной машине ждём список дольше (до 5 с).
            for (var i = 0; i < 80 && !quick.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == "Нитро ФИОЛЕТ"); i++)
                UiShot.Settle(1, 60);
            var result = quick.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == "Нитро ФИОЛЕТ");
            result.Bounds.Height.Should().BeGreaterThanOrEqualTo(44);
            UiDrive.Click(window, result);
            UiShot.Settle(4, 40);
            quick.Entries.Should().ContainSingle().Which.Product.Id.Should().Be("q0");
            quick.SearchBox.Text.Should().BeNullOrEmpty("после добавления поиск очищается");

            // скан штрихкода + Enter — точный товар
            UiDrive.Type(window, quick.SearchBox, "4870145000003");
            window.KeyPress(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, null);
            UiShot.Settle(4, 40);
            quick.Entries.Select(e => e.Product.Id).Should().Equal("q0", "q3");
            // повторный скан того же товара — копий больше
            UiDrive.Type(window, quick.SearchBox, "4870145000003");
            window.KeyPress(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, null);
            UiShot.Settle(4, 40);
            quick.Entries.Single(e => e.Product.Id == "q3").Copies.Should().Be(2);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task ItemsFromReceiving_LandInTheQuickList_WithTheirCopies()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.BulkPriceTagUnlocked = true;
        Seed();
        var window = new BarcodePrintSectionWindow(LabelsHubMode.Print) { SizeToContent = SizeToContent.Manual, Width = 1366, Height = 768 };
        try
        {
            window.Show();
            UiShot.Settle(6, 40);
            window.Hub.ApplyItems([("q0", null, 7), ("q1", "4870145000001", 3), ("q2", null, 0), ("nope", null, 1)], window).Should().BeTrue();
            UiShot.Settle(8, 40);
            window.Hub.Mode.Should().Be(LabelsHubMode.Quick, "позиции из приёмки открывают «Быструю печать»");
            var quick = window.Hub.Quick;
            quick.Entries.Select(e => (e.Product.Id, e.Copies)).Should().Equal(("q0", 7), ("q1", 3), ("q2", 1));
            quick.Entries[1].Code.Should().BeNull("основной штрихкод — как у товара");
            quick.StatusText.Should().Contain("1 товаров нет в каталоге");
            quick.PreviewImages.Should().Be(3);
            // та же позиция есть и в «Подробной печати»
            window.Hub.PrintHost.View!.BuildItems().Select(i => (i.Product.Id, i.Copies)).Should().Contain(("q0", 7));
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task SelectionFromTheProductsTab_AlsoLandsInTheQuickList()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.BulkPriceTagUnlocked = true;
        Seed();
        var window = new BarcodePrintSectionWindow(LabelsHubMode.Print) { SizeToContent = SizeToContent.Manual, Width = 1366, Height = 768 };
        try
        {
            window.Show();
            UiShot.Settle(6, 40);
            window.Hub.ApplySelection(["q4", "q5"], window).Should().BeTrue();
            UiShot.Settle(6, 40);
            window.Hub.Mode.Should().Be(LabelsHubMode.Quick);
            window.Hub.Quick.Entries.Select(e => e.Product.Id).Should().Equal("q4", "q5");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ печать

    [AvaloniaFact]
    public async Task Print_SendsTheSameTemplateAsThePreview_ForEveryItem_WithCopies()
    {
        await TestHost.WarmAsync();
        var printed = new List<LabelPrintRequest>();
        BarcodePrintView.ThermalPrintOverride = r => { printed.Add(r); return LabelPrintResult.Success; };
        var (window, quick) = Open(1366, 768, AppLanguage.Russian);
        try
        {
            UiShot.Settle(6, 40);
            // пустой список — печатать нечего
            UiDrive.Click(window, quick.PrintButton);
            UiShot.Settle(6, 40);
            printed.Should().BeEmpty();
            quick.StatusText.Should().Contain("Добавьте хотя бы один товар");

            quick.AddProduct(CatalogCacheService.Products[0], null, 3);
            quick.AddProduct(CatalogCacheService.Products[1], null, 1);
            UserPreferences.Instance.StoreName = "MARKET PLUS";
            var expected = quick.BuildTemplate();
            UiDrive.Click(window, quick.PrintButton);
            UiShot.Settle(10, 60);
            printed.Should().HaveCount(2);
            printed.Select(r => r.Copies).Should().Equal(3, 1);
            printed.Select(r => r.ProductName).Should().Equal("Нитро ФИОЛЕТ", CatalogCacheService.Products[1].Title);
            printed[0].Barcode.Should().Be("4870145000000");
            printed[0].PriceText.Should().Be("65,00 сом");
            printed[0].StoreName.Should().Be("MARKET PLUS");
            printed[0].PrinterName.Should().Be("TEST-PRN");
            var t = printed[0].Template;
            (t.WidthMm, t.HeightMm, t.Frame, t.Price.Enabled, t.Barcode.Enabled, t.StoreName.Enabled).Should().Be((57d, 38d, true, true, true, true));
            (t.ProductName.YMm, t.Barcode.YMm, t.Price.YMm, t.ProductName.FontSizePx).Should().Be((expected.ProductName.YMm, expected.Barcode.YMm, expected.Price.YMm, expected.ProductName.FontSizePx), "печатается ровно то, что в предпросмотре");
            quick.StatusText.Should().Contain("отправлено на печать 4 этикеток");
            quick.PrintButton.IsEnabled.Should().BeTrue();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Template_ChosenInTheList_IsPrinted_AndPrintWithThis_MakesItTheWorkingOne()
    {
        await TestHost.WarmAsync();
        var printed = new List<LabelPrintRequest>();
        BarcodePrintView.ThermalPrintOverride = r => { printed.Add(r); return LabelPrintResult.Success; };
        var savedWork = LabelTemplateStore.Exists ? LabelTemplateStore.Load() : null;
        var (window, quick) = Open(1366, 768, AppLanguage.Russian);
        try
        {
            quick.AddProduct(CatalogCacheService.Products[0], null, 1);
            var combo = ByName<ComboBox>(quick, "QuickTemplateCombo");
            combo.SelectedIndex = combo.Items.Cast<string>().ToList().IndexOf(LabelDesignPresets.ById("tag_qr")!.Name());
            UiShot.Settle(6, 40);
            // сохранение — с задержкой (таймер), в тесте записываем сразу
            typeof(QuickLabelsView).GetMethod("Flush", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(quick, null);
            QuickLabelSettingsStore.Load().Template.Should().Be("preset:tag_qr");
            Shown(ByName<CheckBox>(quick, "QuickBarcode")).Should().BeFalse("галочки — только у «Быстрой»");
            UiDrive.Click(window, quick.PrintButton);
            UiShot.Settle(10, 60);
            printed.Should().ContainSingle().Which.Template.BarcodeFormat.Should().Be(LabelBarcodeFormat.QrCode);

            window.Hub.ShowMode(LabelsHubMode.Templates);
            UiShot.Settle(8, 40);
            var use = window.Hub.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Печатать этим");
            UiDrive.Click(window, use);
            UiShot.Settle(8, 40);
            window.Hub.Mode.Should().Be(LabelsHubMode.Quick);
            QuickLabelSettingsStore.Load().Template.Should().Be(QuickLabelSettings.TemplateWork);
            printed.Clear();
            UiDrive.Click(window, window.Hub.Quick.PrintButton);
            UiShot.Settle(10, 60);
            var work = LabelTemplateStore.Load();
            var t = printed.Should().ContainSingle().Subject.Template;
            (t.WidthMm, t.HeightMm).Should().Be((work.WidthMm, work.HeightMm), "печатается рабочий шаблон — тот, что выбран «Печатать этим»");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            if (savedWork != null)
                LabelTemplateStore.Save(savedWork);
        }
    }

    [AvaloniaFact]
    public async Task Print_ExtraBarcodeSwitch_AddsLabelsForAdditionalCodes_AndNoPrinterGivesAHint()
    {
        await TestHost.WarmAsync();
        var printed = new List<LabelPrintRequest>();
        BarcodePrintView.ThermalPrintOverride = r => { printed.Add(r); return LabelPrintResult.Success; };
        var (window, quick) = Open(1366, 768, AppLanguage.Russian);
        try
        {
            CatalogCacheService.Products[0].AlternateBarcodeVariants = [new AlternateBarcodeVariant { Barcode = "4600000000028", Name = "Упаковка", Quantity = 6 }];
            quick.AddProduct(CatalogCacheService.Products[0], null, 2);
            ByName<CheckBox>(quick, "QuickExtraBarcode").IsChecked = true;
            UiDrive.Click(window, quick.PrintButton);
            UiShot.Settle(10, 60);
            printed.Select(r => r.Barcode).Should().Equal("4870145000000", "4600000000028");
            printed[1].VariantText.Should().Be("Упаковка ×6");

            printed.Clear();
            ByName<CheckBox>(quick, "QuickExtraBarcode").IsChecked = false;
            UiDrive.Click(window, quick.PrintButton);
            UiShot.Settle(10, 60);
            printed.Should().ContainSingle("без «Доп. штрихкод» — только основной");

            // принтер не выбран — понятная подсказка, печати нет
            printed.Clear();
            ByName<ComboBox>(quick, "QuickPrinterCombo").SelectedItem = null;
            UiDrive.Click(window, quick.PrintButton);
            UiShot.Settle(6, 40);
            printed.Should().BeEmpty();
            quick.StatusText.Should().NotBeNullOrWhiteSpace();
        }
        finally
        {
            CatalogCacheService.Products[0].AlternateBarcodeVariants = null;
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ настройки и вкладка

    [AvaloniaFact]
    public async Task Settings_AreSavedToPreferences_AndAFreshViewRestoresThem()
    {
        await TestHost.WarmAsync();
        var (window, quick) = Open(1366, 768, AppLanguage.Russian);
        try
        {
            UiDrive.Click(window, ByName<Button>(quick, "QuickKindLabel"));
            ByName<CheckBox>(quick, "QuickPrice").IsChecked = true;
            ByName<CheckBox>(quick, "QuickFrame").IsChecked = true;
            ByName<ComboBox>(quick, "QuickSizeCombo").SelectedIndex = 3; // 60×40
            ByName<Slider>(quick, "QuickFontSlider").Value = 18;
        }
        finally
        {
            window.Close(); // закрытие вкладки сохраняет настройки сразу
            UiShot.Pump();
        }
        UserPreferences.Instance.QuickLabelsJson.Should().NotBeNullOrWhiteSpace();
        var saved = QuickLabelSettingsStore.Load();
        (saved.Kind, saved.Label.Price, saved.Label.Frame, saved.Label.WidthMm, saved.Label.HeightMm, saved.Label.FontSize).Should().Be((QuickLabelKind.Label, true, true, 60d, 40d, 18d));
        saved.Tag.WidthMm.Should().Be(57, "ценник не тронут");

        var (window2, quick2) = Open(1366, 768, AppLanguage.Russian);
        try
        {
            window2.Hub.Mode.Should().Be(LabelsHubMode.Quick);
            quick2.Settings.Kind.Should().Be(QuickLabelKind.Label);
            ByName<CheckBox>(quick2, "QuickFrame").IsChecked.Should().BeTrue();
            ByName<ComboBox>(quick2, "QuickSizeCombo").SelectedIndex.Should().Be(3);
            ByName<Slider>(quick2, "QuickFontSlider").Value.Should().Be(18);
        }
        finally
        {
            window2.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task AdvancedEditorButton_OpensTheFullEditorMode_AndDetailedPrintKeepsItsFeatures()
    {
        await TestHost.WarmAsync();
        UserPreferences.Instance.LabelEditorUnlocked = true;
        var (window, quick) = Open(1366, 768, AppLanguage.Russian);
        try
        {
            UiDrive.AllText(window).Should().Contain("Все настройки печати").And.Contain("Ценники на полки").And.Contain("Редактор").And.Contain("Шаблоны");
            UiDrive.Click(window, ByName<Button>(quick, "QuickEditorButton"));
            UiShot.Settle(8, 40);
            window.Hub.Mode.Should().Be(LabelsHubMode.Editor);
            window.Hub.Designer.Should().NotBeNull("прежний редактор на месте");

            window.Hub.ShowMode(LabelsHubMode.Print);
            UiShot.Settle(8, 40);
            window.Hub.PrintHost.View.Should().NotBeNull("прежняя «Печать» (карточки, A4, генерация) работает как раньше");
            window.Hub.PrintHost.View!.IsEffectivelyVisible.Should().BeTrue();
            window.Hub.ShowMode(LabelsHubMode.Quick);
            UiShot.Settle(8, 40);
            quick.IsEffectivelyVisible.Should().BeTrue();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task NotPurchased_ShowsTheSerialNumberHint_InsteadOfQuickPrint()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.BulkPriceTagUnlocked = false;
        var window = new BarcodePrintSectionWindow(LabelsHubMode.Quick) { SizeToContent = SizeToContent.Manual, Width = 1024, Height = 600 };
        try
        {
            window.Show();
            UiShot.Settle(8, 40);
            window.Hub.Mode.Should().Be(LabelsHubMode.Quick);
            window.GetVisualDescendants().OfType<QuickLabelsView>().Where(q => q.IsEffectivelyVisible).Should().BeEmpty("печать не куплена — вместо неё подсказка");
            UiDrive.AllText(window).Should().Contain("Ввести серийный номер");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
