using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-17 (сфера «Аптека»): окна сферы в Avalonia.Headless на 1024×600 и 1366×768 (ru, ky, uz и сенсорная тема): блок «Лекарство» в карточке товара и аптечные подписи вкладки «Упаковка»
/// (поля и подписи не налезают, текст не обрезан, окно вписывается в экран — как в NewWindowCheck), плитка каталога со значком «РЕЦЕПТ» и строкой «МНН · доза · форма» только в этой сфере,
/// окно «Аналоги по МНН». Заглушка сервера не нужна: окна работают с данными в памяти, файл данных лекарств — во временной папке. Снимки для глаз: %TEMP%\nurmarket-tests\ui-actual.</summary>
[Collection("UiScenarios")]
public sealed class PharmacyUiTests : IDisposable
{
    private readonly string _sphere = UserPreferences.Instance.MarketSphere;
    private readonly string? _detail = UserPreferences.Instance.MarketSphereDetail;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "pharmacy-ui-" + Guid.NewGuid().ToString("N")[..8]);

    public PharmacyUiTests()
    {
        TestHost.Ensure();
        Directory.CreateDirectory(_dir);
        PharmacyMetaStore.FileOverride = Path.Combine(_dir, "pharmacy-meta.json");
        PharmacyMetaStore.ResetForTests();
    }

    public void Dispose()
    {
        var p = UserPreferences.Instance;
        p.MarketSphere = _sphere;
        p.MarketSphereDetail = _detail;
        ModalShell.WorkingAreaForTests = null;
        PharmacyMetaStore.FileOverride = null;
        PharmacyMetaStore.ResetForTests();
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    public static IEnumerable<object[]> Matrix() =>
        from s in new[] { new UiSize(1024, 600), new UiSize(1366, 768) }
        from v in new (UiTheme Theme, AppLanguage Lang)[]
        {
            (UiTheme.Light, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Kyrgyz), (UiTheme.Touch, AppLanguage.Uzbek),
        }
        select new object[] { s.Width, s.Height, v.Theme, v.Lang };

    private static void Pharmacy()
    {
        var p = UserPreferences.Instance;
        p.MarketSphere = MarketSpheres.Grocery;
        p.MarketSphereDetail = PharmacyProfile.Id;
    }

    private static CatalogProductTileVm Tile(string id, string name, double qty, string price) =>
        new(id, name, price + " сом", false, null) { Quantity = qty, Unit = "шт" };

    // ───────────── карточка товара ─────────────

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Product_card_medicine_block_fits_and_nothing_overlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        Pharmacy();
        await NewWindowCheck.Check(() => new ProductEditDialog(), "pharmacy-card", theme, lang, new UiSize(w, h), after: window =>
        {
            UiDrive.Find<TabControl>(window, "ProductTabs").SelectedIndex = 1; // «Категория и коды»: блок «Лекарство»
            UiShot.Settle();
            var block = UiDrive.Find<StackPanel>(window, "PharmacyBlock");
            block.IsVisible.Should().BeTrue();
            UiDrive.Find<StackPanel>(window, "AutoPartBlock").IsVisible.Should().BeFalse();
            var texts = UiDrive.AllText(window);
            texts.Should().Contain(Tr.T("МНН (действующее вещество)", "МНН (таасир этүүчү зат)", "INN (active substance)", "Etken madde (INN)", "MNN (ta'sir etuvchi modda)"))
                .And.Contain(PharmacyProfile.RxLabel);
            block.GetVisualDescendants().OfType<TextBox>().Should().HaveCount(4, "МНН, форма, дозировка, производитель");
            block.GetVisualDescendants().OfType<CheckBox>().Should().ContainSingle();
            block.GetVisualDescendants().OfType<Button>().Count(b => b.Height == 40).Should().Be(PharmacyProfile.Forms.Count, "чипы форм выпуска");
            return Task.CompletedTask;
        });
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Pack_tab_has_blister_and_pack_block_and_fits(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        Pharmacy();
        await NewWindowCheck.Check(() => new ProductEditDialog(), "pharmacy-pack", theme, lang, new UiSize(w, h), after: window =>
        {
            UiDrive.Find<TabControl>(window, "ProductTabs").SelectedIndex = 2; // «Упаковка»
            UiShot.Settle();
            var block = UiDrive.Find<StackPanel>(window, "PharmacyPackBlock");
            block.IsVisible.Should().BeTrue("в аптеке вместо «пачки и штук» — продажа блистером и упаковкой");
            var texts = UiDrive.AllText(window);
            texts.Should().Contain(PharmacyProfile.PackHead).And.Contain(PharmacyProfile.BlisterQtyLabel).And.Contain(PharmacyProfile.BlisterPriceLabel)
                .And.Contain(PharmacyProfile.PackQtyLabel).And.Contain(PharmacyProfile.PackPriceLabel);
            block.GetVisualDescendants().OfType<TextBox>().Select(t => t.Name).Should().Equal("PhBlisterQty", "PhBlisterPrice", "PhPackQty", "PhPackPrice");
            block.GetVisualDescendants().OfType<Button>().Select(b => (string)b.Content!).Should().Equal(PharmacyProfile.PackTemplates.Select(t => t.Title.Get()));
            UiDrive.Find<TextBlock>(window, "PackQtyLabel").IsEffectivelyVisible.Should().BeFalse("общий блок «Штук в упаковке / цена за штуку» (packages_input) в аптеке скрыт");
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task Pack_block_fields_become_sale_units_input_and_bad_numbers_are_refused()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Pharmacy();
        var dlg = new ProductEditDialog();
        try
        {
            using var _ = UiShot.Render(dlg);
            UiDrive.Find<TabControl>(dlg, "ProductTabs").SelectedIndex = 2;
            UiShot.Settle();
            UiDrive.Find<TextBox>(dlg, "PhBlisterQty").Text = "10";
            UiDrive.Find<TextBox>(dlg, "PhPackQty").Text = "30";
            UiDrive.Find<TextBox>(dlg, "PhPackPrice").Text = "150";

            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var request = new NurMarketKassa.Services.Api.ProductEditRequest { Name = "Парацетамол", IsNew = true };
            typeof(ProductEditDialog).GetMethod("ApplyPharmacyRequest", flags)!.Invoke(dlg, new object[] { request });
            request.SaleUnitsInput.Should().NotBeNull();
            request.SaleUnitsInput!.Select(u => u.Factor).Should().BeEquivalentTo(new[] { 10m, 30m });
            request.SaleUnitsInput.Single(u => u.Factor == 30m).Price.Should().Be(150m);
            request.EnablePieceSale.Should().BeFalse("packages_input аптека не использует");
            typeof(ProductEditDialog).GetMethod("PharmacyPackError", flags)!.Invoke(dlg, null).Should().BeNull();

            UiDrive.Find<TextBox>(dlg, "PhBlisterQty").Text = "40"; // блистер больше упаковки
            typeof(ProductEditDialog).GetMethod("PharmacyPackError", flags)!.Invoke(dlg, null).Should().NotBeNull();
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
    }

    // ───────────── окно «Чем продать» ─────────────

    [AvaloniaTheory]
    [InlineData(1024, 600, AppLanguage.Russian)]
    [InlineData(1024, 600, AppLanguage.Kyrgyz)]
    [InlineData(1024, 600, AppLanguage.Uzbek)]
    [InlineData(1366, 768, AppLanguage.Russian)]
    public async Task Sale_unit_choice_window_fits_and_numbers_pick_rows(int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        Pharmacy();
        ModalShell.WorkingAreaForTests = new Size(width, height);
        var unitBlister = new ProductSaleUnits.Unit { Id = "11", Name = "Блистер", Factor = 10m, Price = 55m };
        var unitPack = new ProductSaleUnits.Unit { Id = "12", Name = "Упаковка с очень длинным названием для проверки обрезания текста", Factor = 30m };
        ProductSaleUnits.Set("long", new[] { unitBlister, unitPack });
        var choices = PharmacySaleUnits.Choices("long", "табл", 6m);
        var window = new SaleUnitChoiceWindow("Парацетамол Эффект 500 мг таблетки, очень длинное название для проверки обрезания", choices);
        try
        {
            using (UiShot.Render(window)) { }
            window.Bounds.Height.Should().BeLessThanOrEqualTo(height * 0.85 + 36);
            var texts = UiDrive.AllText(window);
            texts.Should().Contain("1").And.Contain("2").And.Contain("3");
            texts.Should().Contain("55,00", "цена блистера");
            TextClipChecker.Find(window, "pharmacy-sale-unit", lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", _ => "ru" }).Should().BeEmpty();
            window.KeyPress(Avalonia.Input.Key.D2, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Digit2, "2");
            window.Result.Should().NotBeNull();
            window.Result!.Unit!.Factor.Should().Be(10m, "цифра 2 — блистер");
        }
        finally
        {
            ProductSaleUnits.ResetForTests();
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Product_card_other_sphere_has_no_medicine_block_and_old_pack_wording()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var p = UserPreferences.Instance;
        p.MarketSphere = MarketSpheres.Grocery;
        p.MarketSphereDetail = null;
        var dlg = new ProductEditDialog();
        try
        {
            using var _ = UiShot.Render(dlg);
            UiDrive.Find<TabControl>(dlg, "ProductTabs").SelectedIndex = 1; // содержимое вкладки строится только когда она выбрана
            UiShot.Settle();
            UiDrive.Find<StackPanel>(dlg, "PharmacyBlock").IsVisible.Should().BeFalse("вне «Аптеки» блока «Лекарство» нет");
            UiDrive.Find<TabControl>(dlg, "ProductTabs").SelectedIndex = 2; // «Упаковка» тоже строится лениво
            UiShot.Settle();
            UiDrive.Find<TextBlock>(dlg, "PackQtyLabel").Text.Should().Be("Штук в упаковке");
            UiDrive.Find<StackPanel>(dlg, "PharmacyPackBlock").IsVisible.Should().BeFalse("вне «Аптеки» блока «Блистер / упаковка» нет");
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
    }

    // ───────────── плитка каталога ─────────────

    [AvaloniaTheory]
    [InlineData(1024, AppLanguage.Russian)]
    [InlineData(1024, AppLanguage.Kyrgyz)]
    [InlineData(1024, AppLanguage.Uzbek)]
    [InlineData(1366, AppLanguage.Russian)]
    public async Task Catalog_tile_shows_rx_badge_and_inn_line_only_in_the_sphere(int width, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        Pharmacy();
        using var built = CatalogListFixture.Create(width, 640);
        PharmacyMetaStore.Set("p1", new PharmacyInfo { Inn = "парацетамол", Dose = "500 мг", Form = "таблетки", Rx = true });
        UiShot.Render(built.Window).Dispose();
        var texts = built.Window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();
        texts.Should().Contain(PharmacyProfile.RxBadge, "значок «по рецепту»");
        texts.Should().Contain("парацетамол · 500 мг · таблетки", "МНН, дозировка и форма мелкой строкой");

        var plain = UserPreferences.Instance;
        plain.MarketSphereDetail = null;
        using var plainBuilt = CatalogListFixture.Create(width, 640);
        UiShot.Render(plainBuilt.Window).Dispose();
        var plainTexts = plainBuilt.Window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();
        plainTexts.Should().NotContain(PharmacyProfile.RxBadge);
        plainTexts.Should().NotContain(t => t.Contains("парацетамол"));
    }

    // ───────────── аналоги по МНН ─────────────

    [AvaloniaTheory]
    [InlineData(1024, 600, AppLanguage.Russian)]
    [InlineData(1024, 600, AppLanguage.Kyrgyz)]
    [InlineData(1024, 600, AppLanguage.Uzbek)]
    [InlineData(1366, 768, AppLanguage.Russian)]
    public async Task Inn_analogs_window_fits_and_empty_state_explains_what_to_fill(int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        Pharmacy();
        ModalShell.WorkingAreaForTests = new Size(width, height);
        PharmacyMetaStore.Set("a", new PharmacyInfo { Inn = "парацетамол", Dose = "500 мг", Form = "таблетки" });
        PharmacyMetaStore.Set("b", new PharmacyInfo { Inn = "парацетамол", Dose = "500 мг", Form = "таблетки", Rx = true });
        var source = Tile("a", "Панадол Экстра с очень длинным названием для проверки обрезания текста", 5, "120.00");
        var analogs = new List<CatalogProductTileVm> { Tile("b", "Парацетамол Эффект", 4, "80.00"), Tile("c", "Цефекон Д", 0, "60.00") };
        var window = new AnalogsWindow(source, analogs, _ => { }, byInn: true);
        var empty = new AnalogsWindow(source, new List<CatalogProductTileVm>(), _ => { }, byInn: true);
        try
        {
            using (UiShot.Render(window)) { }
            window.Bounds.Height.Should().BeLessThanOrEqualTo(height * 0.85 + 36);
            UiDrive.AllText(window).Should().Contain("парацетамол", "в подзаголовке МНН препарата");
            TextClipChecker.Find(window, "pharmacy-analogs", lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", _ => "ru" }).Should().BeEmpty();

            using (UiShot.Render(empty)) { }
            new[] { "МНН", "MNN", "INN" }.Should().Contain(x => UiDrive.AllText(empty).Contains(x), "пустой список объясняет, что заполнить МНН в карточке");
        }
        finally
        {
            window.Close();
            empty.Close();
            UiShot.Pump();
        }
    }
}
