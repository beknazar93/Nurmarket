using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (задачи владельца): один вход «Печать» с переключателем «Все настройки печати» и отдельное окно «Ценники на полки» (поиск и сканер, категория,
/// «Изменились цены», печать теми же настройками ценника). Печать подменена — на принтер ничего не уходит.</summary>
[Collection("UiScenarios")]
public sealed class ShelfTagsUiTests : IDisposable
{
    private readonly bool _savedUnlocked = UserPreferences.Instance.BulkPriceTagUnlocked;
    private readonly string? _savedQuick = UserPreferences.Instance.QuickLabelsJson;
    private readonly string? _savedPrinterPath = UserPreferences.Instance.LabelPrinterDevicePath;
    private readonly Func<LabelPrintRequest, LabelPrintResult>? _savedThermal = BarcodePrintView.ThermalPrintOverride;
    private readonly Func<IReadOnlyList<DiscoveredPrinter>>? _savedPrinters = BarcodePrintView.PrinterListOverride;
    private readonly string? _savedPath = ShelfPriceTracker.PathOverride;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "shelf-" + Guid.NewGuid().ToString("N")[..8]);
    private List<CatalogProductTileVm>? _savedProducts;

    public ShelfTagsUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        Directory.CreateDirectory(_dir);
        ShelfPriceTracker.PathOverride = Path.Combine(_dir, ShelfPriceTracker.FileName);
    }

    public void Dispose()
    {
        UserPreferences.Instance.BulkPriceTagUnlocked = _savedUnlocked;
        UserPreferences.Instance.QuickLabelsJson = _savedQuick;
        UserPreferences.Instance.LabelPrinterDevicePath = _savedPrinterPath;
        BarcodePrintView.ThermalPrintOverride = _savedThermal;
        BarcodePrintView.PrinterListOverride = _savedPrinters;
        ShelfPriceTracker.PathOverride = _savedPath;
        if (_savedProducts != null)
        {
            CatalogCacheService.Products.Clear();
            CatalogCacheService.Products.AddRange(_savedProducts);
        }
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static CatalogProductTileVm Product(int i, string price) => new("s" + i, "Печенье номер " + i + " с длинным названием", price + " сом", false)
    {
        Barcode = (4870145100000L + i).ToString(), Unit = "шт", Quantity = 5, Category = "Категория " + i % 3,
    };

    private void Seed()
    {
        _savedProducts ??= CatalogCacheService.Products.ToList();
        CatalogCacheService.Products.Clear();
        for (var i = 0; i < 12; i++)
            CatalogCacheService.Products.Add(Product(i, (50 + i).ToString()));
        UserPreferences.Instance.BulkPriceTagUnlocked = true;
        BarcodePrintView.PrinterListOverride = () => [new DiscoveredPrinter("Тестовый принтер", "TEST-PRN")];
        UserPreferences.Instance.LabelPrinterDevicePath = "TEST-PRN";
    }

    [AvaloniaFact]
    public void PriceTracker_RemembersPrintedPrices_AndShowsOnlyRealChanges()
    {
        var list = new List<CatalogProductTileVm> { Product(1, "50"), Product(2, "60") };
        ShelfPriceTracker.Changed(list).Should().BeEmpty("первое обращение запоминает нынешние цены");
        list[0] = Product(1, "55");
        list.Add(Product(3, "70")); // новый товар запоминается молча
        ShelfPriceTracker.Changed(list).Select(p => p.Id).Should().Equal("s1");
        ShelfPriceTracker.Changed(list).Should().HaveCount(1, "пока ценник не напечатан — остаётся в списке");
        ShelfPriceTracker.MarkPrinted(list);
        ShelfPriceTracker.Changed(list).Should().BeEmpty();
        list[2] = Product(3, "71");
        ShelfPriceTracker.Changed(list).Select(p => p.Id).Should().Equal("s3");
        CompanyStoreRegistry.CompanyItems.Should().Contain(ShelfPriceTracker.FileName).And.Contain(ShelfPriceTracker.FileName + ".bak");
    }

    [AvaloniaTheory]
    [InlineData(1024, 600, AppLanguage.Kyrgyz)]
    [InlineData(1366, 768, AppLanguage.Russian)]
    public async Task ShelfWindow_ChangedPrices_Scanner_Print_DoesNotChangeTheChosenPrintKind(int w, int h, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        Seed();
        var settings = QuickLabelSettings.CreateDefault();
        settings.Kind = QuickLabelKind.Label;
        UserPreferences.Instance.QuickLabelsJson = settings.ToJson();
        ShelfPriceTracker.Changed(CatalogCacheService.Products.ToList()); // прежние цены напечатаны
        CatalogCacheService.Products[4] = Product(4, "99");
        var printed = new List<LabelPrintRequest>();
        BarcodePrintView.ThermalPrintOverride = r => { printed.Add(r); return LabelPrintResult.Success; };

        var window = new ShelfTagsWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiShot.Settle(10, 40);
            var picker = window.Picker;
            var view = window.View;
            view.Settings.Kind.Should().Be(QuickLabelKind.Tag, "окно — про ценники");
            view.GetVisualDescendants().OfType<Control>().Where(c => c.Name is "QuickKindLabel" or "QuickBulk" or "QuickEditorButton")
                .Should().OnlyContain(c => !c.IsEffectivelyVisible);
            picker.Found.Should().BeEmpty("пока ничего не искали");

            picker.ChangedOnly.IsChecked = true;
            UiShot.Settle(4);
            picker.Found.Select(p => p.Id).Should().Equal("s4");
            using (var shot = UiShot.Render(window))
                Save(shot, $"shelf-{lang}-{w}x{h}");
            picker.AddAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            picker.AddAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.Entries.Should().ContainSingle("повторное «Добавить все» копии не удваивает");

            picker.ChangedOnly.IsChecked = false;
            picker.SearchBox.Text = CatalogCacheService.Products[7].Barcode;
            picker.SearchBox.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            view.Entries.Select(e => e.Product.Id).Should().Contain("s7", "скан штрихкода добавляет товар");
            picker.SearchBox.Text.Should().BeNullOrEmpty();

            await view.PrintAsync();
            UiShot.Settle(6, 40);
            printed.Should().HaveCount(2);
            ShelfPriceTracker.Changed(CatalogCacheService.Products.ToList()).Should().BeEmpty("напечатанные ушли из «Изменились цены»");

            // поля отбора не налезают друг на друга и не уезжают за край
            var fields = new Control[] { picker.SearchBox, picker.CategoryBox, picker.ChangedOnly }
                .Select(c => (c, Rect: new Rect(c.TranslatePoint(default, window)!.Value, c.Bounds.Size))).ToList();
            foreach (var (c, rect) in fields)
                rect.Right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 1, c.Name);
            for (var a = 0; a < fields.Count; a++)
                for (var b = a + 1; b < fields.Count; b++)
                    fields[a].Rect.Deflate(1).Intersects(fields[b].Rect.Deflate(1)).Should().BeFalse($"{fields[a].c.Name} / {fields[b].c.Name}");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
        QuickLabelSettingsStore.Load().Kind.Should().Be(QuickLabelKind.Label, "выбранный в «Печати» вид не изменился");
    }

    // 2026-12-03 (живая проверка 1.18.2): при обычном размере окна предпросмотр уходил ниже видимой области — он должен быть виден без прокрутки.
    [AvaloniaTheory]
    [InlineData(1100, 720, 57, 38, AppLanguage.Russian)]   // обычный размер окна
    [InlineData(1100, 681, 57, 38, AppLanguage.Russian)]   // экран 1366×768
    [InlineData(992, 681, 57, 38, AppLanguage.Kyrgyz)]     // экран 1024×768
    [InlineData(1100, 720, 100, 100, AppLanguage.Russian)] // большой ценник
    public async Task ShelfWindow_Preview_IsVisibleWithoutScrolling(int w, int h, double widthMm, double heightMm, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        Seed();
        UserPreferences.Instance.StoreName = "Market";
        var settings = QuickLabelSettings.CreateDefault();
        settings.Tag.WidthMm = widthMm;
        settings.Tag.HeightMm = heightMm;
        UserPreferences.Instance.QuickLabelsJson = settings.ToJson();
        var window = new ShelfTagsWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            window.View.AddItems([("s1", null, 0), ("s2", null, 0)]);
            window.Picker.SearchBox.Text = "Печенье";
            UiShot.Settle(10, 40);
            window.View.RefreshPreview();
            UiShot.Settle(6, 40);
            using (var shot = UiShot.Render(window))
                Save(shot, $"shelf-preview-{lang}-{w}x{h}-{widthMm}x{heightMm}");
            var strip = window.View.PreviewStrip;
            var scroll = strip.GetVisualAncestors().OfType<ScrollViewer>().First();
            var card = strip.GetVisualAncestors().OfType<Border>().First();
            Rect In(Control c) => new(c.TranslatePoint(default, window)!.Value, c.Bounds.Size);
            scroll.Offset.Y.Should().Be(0);
            strip.Children.Count.Should().BeGreaterThan(0);
            In(card).Bottom.Should().BeLessThanOrEqualTo(In(scroll).Bottom + 1, "предпросмотр виден без прокрутки");
            In(card).Bottom.Should().BeLessThanOrEqualTo(window.Bounds.Height + 1);
            foreach (var tag in strip.Children)
            {
                In((Control)tag).Height.Should().BeGreaterThan(85, "ценник в предпросмотре остаётся читаемым");
                In((Control)tag).Right.Should().BeLessThanOrEqualTo(In(card).Right + 1);
                In((Control)tag).Bottom.Should().BeLessThanOrEqualTo(In(scroll).Bottom + 1, "ценник виден целиком");
            }
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task LabelsTab_OneEntryPrint_AllSettingsToggle_AndShelfButton()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Seed();
        var window = new BarcodePrintSectionWindow(LabelsHubMode.Quick) { SizeToContent = SizeToContent.Manual, Width = 1024, Height = 600 };
        window.Show();
        try
        {
            UiShot.Settle(8, 40);
            var hub = window.Hub;
            hub.ShelfTagsButton.IsEffectivelyVisible.Should().BeTrue();
            ToggleButton Button(string text) => hub.GetVisualDescendants().OfType<ToggleButton>().First(b => UiDrive.TextOf(b) == text);
            Button(LabelsHubView.ModeText(LabelsHubMode.Quick)).IsChecked.Should().BeTrue();
            UiDrive.Click(window, Button(LabelsHubView.ModeText(LabelsHubMode.Print)));
            UiShot.Settle(8, 40);
            hub.Mode.Should().Be(LabelsHubMode.Print);
            Button(LabelsHubView.ModeText(LabelsHubMode.Quick)).IsChecked.Should().BeTrue("это тот же раздел «Печать»");
            UiDrive.Click(window, Button(LabelsHubView.BackToSimpleText));
            UiShot.Settle(8, 40);
            hub.Mode.Should().Be(LabelsHubMode.Quick);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    private static void Save(SkiaSharp.SKBitmap shot, string name)
    {
        using var image = SkiaSharp.SKImage.FromBitmap(shot);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, name + ".png"), data.ToArray());
    }
}
