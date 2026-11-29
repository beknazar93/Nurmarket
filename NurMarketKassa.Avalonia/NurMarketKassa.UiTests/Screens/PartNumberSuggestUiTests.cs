using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-28 (владелец, «Автозапчасти»: «добавление товара по каталожным номерам — как при сканере сразу выходили название и марка»): в карточке нового товара набранный
/// «Каталожный номер» (пауза 0,6 с) находит товар компании, под полем появляется плашка «Найдено: название · марка — Подставить»; поля заполняются только по кнопке (марка — у того же товара),
/// набранное не затирается без нажатия; в других сферах и у существующего товара плашки нет. Окна — Avalonia.Headless на 1024×600, ru / ky / uz.</summary>
[Collection("UiScenarios")]
public sealed class PartNumberSuggestUiTests : IDisposable
{
    private readonly string _sphere = UserPreferences.Instance.MarketSphere;
    private readonly string? _detail = UserPreferences.Instance.MarketSphereDetail;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "partsuggest-ui-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<CatalogProductTileVm> _savedCatalog;

    public PartNumberSuggestUiTests()
    {
        TestHost.Ensure();
        Directory.CreateDirectory(_dir);
        PartMetaStore.FileOverride = Path.Combine(_dir, "autopart-meta.json");
        PartMetaStore.ResetForTests();
        _savedCatalog = CatalogCacheService.Products.ToList();
    }

    public void Dispose()
    {
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_savedCatalog);
        var p = UserPreferences.Instance;
        p.MarketSphere = _sphere;
        p.MarketSphereDetail = _detail;
        ModalShell.WorkingAreaForTests = null;
        PartMetaStore.FileOverride = null;
        PartMetaStore.ResetForTests();
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", _ => "ru" };

    private static void AutoParts(bool on)
    {
        var p = UserPreferences.Instance;
        p.MarketSphere = MarketSpheres.Grocery;
        p.MarketSphereDetail = on ? AutoPartsProfile.Id : null;
    }

    private void SeedCatalog()
    {
        PartMetaStore.Set("1", new AutoPartInfo { PartNo = "0986452041", Oem = new List<string> { "044650K090" }, Cross = new List<string> { "FDB1234" }, Fits = new List<string> { "Toyota Camry 2012-2017" } });
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.Add(new CatalogProductTileVm("1", "Колодки тормозные передние", "100.00 сом", false, null) { Article = "0 986 452 041", Brand = "Bosch", Category = "Тормоза", Quantity = 4 });
        CatalogCacheService.Products.Add(new CatalogProductTileVm("2", "Фильтр масляный", "50.00 сом", false, null) { Article = "W 712/75", Brand = "Mann", Quantity = 2 });
    }

    private static StackPanel Host(Window w) => UiDrive.Find<StackPanel>(w, "AutoPartBlock").Children.OfType<StackPanel>().First();

    /// <summary>Цикл диспетчера на <paramref name="ms"/> мс: в Headless таймеры DispatcherTimer (пауза поиска 0,6 с) срабатывают только внутри цикла.</summary>
    private static void Spin(int ms)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(ms + 2000)); // страховка
        using var stop = DispatcherTimer.RunOnce(() => cts.Cancel(), TimeSpan.FromMilliseconds(ms));
        Dispatcher.UIThread.MainLoop(cts.Token);
        UiShot.Pump();
    }

    /// <summary>Печатаем в поле и ждём паузу поиска (0,6 с) — плашка должна появиться сама.</summary>
    private static bool TypeAndWait(Window w, TextBox box, string text)
    {
        UiDrive.Type(w, box, text);
        var until = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < until && !Host(w).IsVisible)
            Spin(100);
        return Host(w).IsVisible;
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task Typed_part_number_shows_found_banner_and_button_fills_name_brand_oem_cross_and_fits(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        AutoParts(true);
        SeedCatalog();
        ModalShell.WorkingAreaForTests = new Size(1024, 600);
        var dlg = new ProductEditDialog();
        try
        {
            using var _ = UiShot.Render(dlg);
            UiDrive.Find<TabControl>(dlg, "ProductTabs").SelectedIndex = 1;
            UiShot.Settle();
            // На главной вкладке уже набрано своё название — без нажатия оно остаётся.
            dlg.ProductName = "Мои колодки";
            var code = UiDrive.Find<TextBox>(dlg, "CodeBox");
            TypeAndWait(dlg, code, "0986-452 041").Should().BeTrue("через 0,6 с после ввода номера появляется плашка");
            var all = UiDrive.AllText(dlg);
            all.Should().Contain("Колодки тормозные передние · Bosch");
            dlg.ProductName.Should().Be("Мои колодки", "без нажатия «Подставить» поля не меняются");
            dlg.Brand.Should().BeNullOrEmpty();
            TextClipChecker.Find(dlg, "partsuggest", Code(lang)).Where(v => v.Detail.Contains("Найдено") || v.Detail.Contains("Табылды") || v.Detail.Contains("Topildi")).Should().BeEmpty("текст плашки не обрезан");

            var apply = UiDrive.ButtonByText(dlg, "Подставить", "Коюу", "Qo'yish");
            UiDrive.ButtonByText(dlg, "Открыть товар", "Товарды ачуу", "Mahsulotni ochish").Should().NotBeNull("тот же товар — можно открыть, а не плодить дубль");
            UiDrive.Click(dlg, apply);
            UiShot.Settle();

            dlg.ProductName.Should().Be("Колодки тормозные передние");
            dlg.Brand.Should().Be("Bosch");
            dlg.Category.Should().Be("Тормоза");
            var block = UiDrive.Find<StackPanel>(dlg, "AutoPartBlock");
            var boxes = block.GetVisualDescendants().OfType<TextBox>().Select(t => t.Text ?? "").ToList();
            boxes.Should().Contain("044650K090", "OEM");
            boxes.Should().Contain("FDB1234", "кросс-номер");
            boxes.Should().Contain("Toyota Camry 2012-2017", "подходит к");
            UiDrive.AllText(dlg).Should().Contain("✓");
            // Повторного поиска и плашки «Найдено» после подстановки нет (ввод тот же): кнопки «Подставить» больше нет.
            Spin(1000);
            dlg.GetVisualDescendants().OfType<Button>().Where(x => x.IsEffectivelyVisible && UiDrive.LabelOf(x) is "Подставить" or "Коюу" or "Qo'yish").Should().BeEmpty();
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Part_number_typed_into_oem_field_finds_an_analogue_and_brand_is_not_taken()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        AutoParts(true);
        SeedCatalog();
        var dlg = new ProductEditDialog();
        try
        {
            using var _ = UiShot.Render(dlg);
            UiDrive.Find<TabControl>(dlg, "ProductTabs").SelectedIndex = 1;
            UiShot.Settle();
            var oem = UiDrive.Find<StackPanel>(dlg, "AutoPartBlock").GetVisualDescendants().OfType<TextBox>().First(t => t.AcceptsReturn && (t.Watermark ?? "").ToString()!.Contains("Оригинальные"));
            TypeAndWait(dlg, oem, "04465 0K090").Should().BeTrue();
            UiDrive.AllText(dlg).Should().Contain("тот же OEM");
            UiDrive.ButtonByText(dlg, "Подставить").Should().NotBeNull();
            UiDrive.Click(dlg, UiDrive.ButtonByText(dlg, "Подставить"));
            UiShot.Settle();
            dlg.ProductName.Should().Be("Колодки тормозные передние");
            dlg.Brand.Should().BeNullOrEmpty("марку аналога не подставляем");
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Unknown_number_and_other_spheres_show_nothing()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        AutoParts(true);
        SeedCatalog();
        var dlg = new ProductEditDialog();
        try
        {
            using var _ = UiShot.Render(dlg);
            UiDrive.Find<TabControl>(dlg, "ProductTabs").SelectedIndex = 1;
            UiShot.Settle();
            var code = UiDrive.Find<TextBox>(dlg, "CodeBox");
            UiDrive.Type(dlg, code, "ZZ99887766");
            Spin(1500); // > 0,6 с паузы поиска
            Host(dlg).IsVisible.Should().BeFalse("такого номера нет в каталоге — плашки нет");
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }

        // Другая сфера: блок «Автозапчасть» скрыт, ввод в «Артикул» ничего не ищет.
        AutoParts(false);
        var other = new ProductEditDialog();
        try
        {
            using var _ = UiShot.Render(other);
            UiDrive.Find<TabControl>(other, "ProductTabs").SelectedIndex = 1;
            UiShot.Settle();
            UiDrive.Find<StackPanel>(other, "AutoPartBlock").Children.Should().BeEmpty("вне сферы «Автозапчасти» блок пуст, плашки нет");
            UiDrive.Type(other, UiDrive.Find<TextBox>(other, "CodeBox"), "0986452041");
            Spin(1500);
            UiDrive.AllText(other).Should().NotContain("Найдено:");
        }
        finally
        {
            other.Close();
            UiShot.Pump();
        }
    }
}
