using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-22 (владелец: «в товарах чек бокс выделение тоже верни как было раньше»; «при нажатии на печать этикетки выводил настройки и печать, либо открывал штрихкоды с выбранным товаром»):
/// галочки выбора товаров в списке и плитках «Склад → Товары», «выбрать все», панель массовых действий, зона касания не меньше 44 px, выбор переживает поиск;
/// пункт «Печать этикетки» в «⋯» ничего не печатает молча.
/// 2026-12-04 (владелец): «Печать этикетки» и кнопка панели отмеченных открывают отдельное окно поверх склада только с этими товарами —
/// список «Быстрой печати» вкладки не пополняется и не стирается, после закрытия — те же «Товары» и тот же выбор.</summary>
[Collection("UiScenarios")]
public sealed class ProductsSelectionUiTests : IDisposable
{
    private readonly bool _savedUnlocked = UserPreferences.Instance.BulkPriceTagUnlocked;

    public ProductsSelectionUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        UserPreferences.Instance.BulkPriceTagUnlocked = true;
    }

    public void Dispose() => UserPreferences.Instance.BulkPriceTagUnlocked = _savedUnlocked;

    private static List<CheckBox> RowChecks(WarehouseWindow w) =>
        UiDrive.Find<DataGrid>(w, "ProductsGrid").GetVisualDescendants().OfType<DataGridRow>()
            .Where(r => r.DataContext is CatalogProductTileVm && r.Bounds.Height > 0)
            .Select(r => r.GetVisualDescendants().OfType<CheckBox>().Single()).ToList();

    private static CatalogProductTileVm Product(CheckBox box) => (CatalogProductTileVm)box.DataContext!;

    [AvaloniaTheory]
    [InlineData(1024, 600, AppLanguage.Russian)]
    [InlineData(1366, 768, AppLanguage.Russian)]
    [InlineData(1366, 768, AppLanguage.Kyrgyz)]
    [InlineData(1366, 768, AppLanguage.Uzbek)]
    public async Task List_Checkboxes_Select_Counter_SelectAll_Clear_AndTouchSize(int w, int h, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiShot.Settle(8);
            var checks = RowChecks(window);
            checks.Count.Should().BeGreaterThanOrEqualTo(2);
            checks.Should().OnlyContain(c => c.Bounds.Width >= 44 && c.Bounds.Height >= 44, "зона касания галочки не меньше 44 px");
            var bar = UiDrive.Find<Control>(window, "BulkBar");
            bar.IsVisible.Should().BeFalse();

            UiDrive.Click(window, checks[0]);
            UiShot.Settle(4);
            window.PrintPickedIds.Should().BeEquivalentTo(new[] { Product(checks[0]).Id });
            bar.IsVisible.Should().BeTrue("отмечен товар — видна панель массовых действий");
            UiDrive.Find<TextBlock>(window, "BulkBarCount").Text.Should().Contain("1", "счётчик отмеченных");

            // «выбрать все» в шапке таблицы отмечает все товары страницы
            var header = UiDrive.Find<DataGrid>(window, "ProductsGrid").GetVisualDescendants().OfType<DataGridColumnHeader>()
                .SelectMany(x => x.GetVisualDescendants().OfType<CheckBox>()).Single();
            header.Bounds.Width.Should().BeGreaterThanOrEqualTo(44);
            header.IsChecked.Should().BeNull("отмечена часть страницы — «чёрточка»");
            UiDrive.Click(window, header);
            UiShot.Settle(4);
            window.PrintPickedIds.Should().BeEmpty("клик по «чёрточке» снимает отметки страницы (как раньше)");
            UiDrive.Click(window, header);
            UiShot.Settle(4);
            window.PrintPickedIds.Count.Should().Be(checks.Count, "выбраны все товары страницы");
            RowChecks(window).Should().OnlyContain(c => c.IsChecked == true);

            // «Снять выбор»
            UiDrive.Click(window, UiDrive.Find<Button>(window, "BulkBarClearButton"));
            UiShot.Settle(4);
            window.PrintPickedIds.Should().BeEmpty();
            bar.IsVisible.Should().BeFalse();
            RowChecks(window).Should().OnlyContain(c => c.IsChecked != true);
            FormFieldsOverlapUiTests.FindViolations(window, "products-selection").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty("поля и подписи не налезают");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Selection_SurvivesSearch_AndShowsInTiles()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(8);
            var first = RowChecks(window)[0];
            var picked = Product(first);
            UiDrive.Click(window, first);
            UiShot.Settle(4);
            window.PrintPickedIds.Should().Contain(picked.Id);

            // поиск, которому ничего не соответствует, не сбрасывает выбор
            UiDrive.Type(window, UiDrive.Find<TextBox>(window, "ProductSearchBox"), "zzzzqqq-нет-такого");
            UiShot.Settle(20, 50);
            window.PrintPickedIds.Should().Contain(picked.Id, "выбор сохраняется при поиске/фильтре");
            UiDrive.Find<Control>(window, "BulkBar").IsVisible.Should().BeTrue();
            UiDrive.Find<TextBox>(window, "ProductSearchBox").Text = "";
            UiShot.Settle(20, 50);
            RowChecks(window).Single(c => Product(c).Id == picked.Id).IsChecked.Should().BeTrue("после очистки поиска товар по-прежнему отмечен");

            // плитки: галочка есть, отражает выбор, зона касания 44 px
            var tiles = UiDrive.Find<RadioButton>(window, "ViewTilesRadio");
            tiles.IsChecked = true;
            tiles.RaiseEvent(new RoutedEventArgs(ToggleButton.ClickEvent));
            UiShot.Settle(8);
            var scroll = UiDrive.Find<ScrollViewer>(window, "ProductsTilesScroll");
            scroll.IsVisible.Should().BeTrue();
            var tileChecks = scroll.GetVisualDescendants().OfType<CheckBox>().Where(c => c.DataContext is CatalogProductTileVm && c.Bounds.Height > 0).ToList();
            tileChecks.Should().NotBeEmpty("в плитках тоже есть галочка выбора");
            tileChecks.Should().OnlyContain(c => c.Bounds.Width >= 44 && c.Bounds.Height >= 44);
            tileChecks.Single(c => Product(c).Id == picked.Id).IsChecked.Should().BeTrue();
            var other = tileChecks.First(c => Product(c).Id != picked.Id);
            UiDrive.Click(window, other);
            UiShot.Settle(4);
            window.PrintPickedIds.Should().BeEquivalentTo(new[] { picked.Id, Product(other).Id });
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    private static MenuItem LabelItem(WarehouseWindow w, CatalogProductTileVm p) =>
        w.BuildRowMenu(p).Items.OfType<MenuItem>().Single(i => (Avalonia.Automation.AutomationProperties.GetName(i) ?? "") == WarehouseWindow.RowLabelText);

    private static ReceiptLabelsWindow Dialog(WarehouseWindow w) => w.OwnedWindows.OfType<ReceiptLabelsWindow>().Should().ContainSingle().Subject;

    private static Button BulkPrintButton(WarehouseWindow w) => UiDrive.Find<Control>(w, "BulkBar").GetVisualDescendants().OfType<Button>()
        .Single(b => b.IsEffectivelyVisible && Equals(b.Content, Tr.T("Ценники и штрихкоды", "Баа белгилери жана штрих-коддор", "Price tags and barcodes", "Fiyat etiketleri ve barkodlar", "Narx yorliqlari va shtrix-kodlar")));

    private static void CloseDialog(WarehouseWindow w)
    {
        Dialog(w).Close();
        UiShot.Settle(8, 40);
        w.OwnedWindows.OfType<ReceiptLabelsWindow>().Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task PrintLabelMenuItem_OpensOwnWindow_WithThisProductOnly_NotSilentPrint()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var quickJson = UserPreferences.Instance.QuickLabelsJson;
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(8);
            var checks = RowChecks(window);
            var product = Product(checks[0]);
            var tabs = UiDrive.Find<TabControl>(window, "WarehouseTabs");
            var productsTab = UiDrive.Find<TabItem>(window, "ProductsTabItem");
            tabs.SelectedItem.Should().BeSameAs(productsTab);

            LabelItem(window, product).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            UiShot.Settle(12, 40);
            var dialog = Dialog(window);
            dialog.Heading.Should().Be(ReceiptLabelsWindow.PickedTitle(1));
            dialog.View.Entries.Should().ContainSingle("настройки и печать — в окне, молча ничего не печатается").Which.Product.Id.Should().Be(product.Id);
            CloseDialog(window);
            tabs.SelectedItem.Should().BeSameAs(productsTab, "после закрытия человек там же");

            // несколько отмеченных галочкой — открываются все
            var boxes = RowChecks(window).Take(2).ToList();
            UiDrive.Click(window, boxes[0]);
            UiDrive.Click(window, boxes[1]);
            UiShot.Settle(4);
            var ids = new[] { Product(boxes[0]).Id, Product(boxes[1]).Id };
            window.LabelMenuTargets(Product(boxes[0])).Should().BeEquivalentTo(ids);
            LabelItem(window, Product(boxes[0])).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            UiShot.Settle(12, 40);
            Dialog(window).View.Entries.Select(e => e.Product.Id).Should().BeEquivalentTo(ids);
            CloseDialog(window);
            window.PrintPickedIds.Should().BeEquivalentTo(ids);
            // товар, не входящий в отмеченные, открывается один
            window.LabelMenuTargets(new CatalogProductTileVm("not-picked", "Другой", "1.00 сом", false)).Should().BeEquivalentTo(new[] { "not-picked" });
        }
        finally
        {
            foreach (var owned in window.OwnedWindows.ToList())
                owned.Close();
            window.Close();
            UiShot.Pump();
            UserPreferences.Instance.QuickLabelsJson = quickJson;
        }
    }

    [AvaloniaTheory]
    [InlineData(1024, 600, AppLanguage.Russian)]
    [InlineData(1366, 768, AppLanguage.Kyrgyz)]
    public async Task BulkBarPrint_OpensOwnWindow_SharedListUntouched_SelectionKept(int w, int h, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var quickJson = UserPreferences.Instance.QuickLabelsJson;
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiShot.Settle(8);
            var checks = RowChecks(window);
            checks.Count.Should().BeGreaterThanOrEqualTo(2);
            // набранный вручную общий список «Быстрой печати»
            var manual = Product(checks[1]);
            window.LabelsHub!.Quick.AddProduct(manual, null, 5);
            var picked = Product(checks[0]);
            UiDrive.Click(window, checks[0]);
            UiShot.Settle(4);
            var tabs = UiDrive.Find<TabControl>(window, "WarehouseTabs");
            var productsTab = UiDrive.Find<TabItem>(window, "ProductsTabItem");

            for (var round = 0; round < 2; round++) // повторное открытие копии не удваивает
            {
                UiDrive.Click(window, BulkPrintButton(window));
                UiShot.Settle(12, 40);
                var dialog = Dialog(window);
                dialog.Heading.Should().Be(ReceiptLabelsWindow.PickedTitle(1), lang.ToString());
                UiDrive.AllText(dialog).Should().Contain(ReceiptLabelsWindow.PickedListText);
                dialog.View.Entries.Select(e => (e.Product.Id, e.Copies)).Should().Equal((picked.Id, 1));
                CloseDialog(window);
            }

            tabs.SelectedItem.Should().BeSameAs(productsTab, "после закрытия — те же «Товары»");
            window.PrintPickedIds.Should().BeEquivalentTo(new[] { picked.Id }, "выбор остался");
            UiDrive.Find<Control>(window, "BulkBar").IsVisible.Should().BeTrue();
            window.LabelsHub.Quick.Entries.Select(e => (e.Product.Id, e.Copies)).Should().Equal((manual.Id, 5));
        }
        finally
        {
            foreach (var owned in window.OwnedWindows.ToList())
                owned.Close();
            window.Close();
            UiShot.Pump();
            UserPreferences.Instance.QuickLabelsJson = quickJson;
        }
    }

    [AvaloniaFact]
    public async Task BulkBarPrint_WithoutPurchase_AsksSerialNumber_AndOpensNothing()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        // 2026-12-05 (нестабильный прогон: «ввод номера не спросили»): тариф «Стандарт», оставшийся от соседнего сценария, открывает печать без покупки — на время проверки ставим «Старт».
        var companyProp = typeof(CompanyInfoService).GetProperty(nameof(CompanyInfoService.LastCompany))!;
        var savedCompany = companyProp.GetValue(null);
        var savedPlan = (UserPreferences.Instance.LastKnownPlanName, UserPreferences.Instance.StandardPlanCompanyKey);
        ServerCapabilities.SetPlanForTests(null);
        companyProp.SetValue(null, new CompanyDto { Id = "fake-company-1", SubscriptionPlanName = "Старт" });
        ServerAddons.DirOverride = Directory.CreateTempSubdirectory("nm-sel-").FullName;
        ServerAddons.ResetMemory();
        UserPreferences.Instance.BulkPriceTagUnlocked = false;
        PaidFeatureGate.IsUnlocked(PaidFeature.BulkPriceTag).Should().BeFalse("исходное условие: печать не куплена");
        var prompts = new List<string>();
        var prompt = PaidFeatureGate.SerialPrompt;
        PaidFeatureGate.SerialPrompt = (_, name) => { prompts.Add(name); return null; };
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(8);
            var first = RowChecks(window)[0];
            UiDrive.Click(window, first);
            UiShot.Settle(4);
            UiDrive.Click(window, BulkPrintButton(window));
            UiShot.Settle(8);
            prompts.Should().ContainSingle("платность не обойти и через окно");
            window.OwnedWindows.OfType<ReceiptLabelsWindow>().Should().BeEmpty();
            window.PrintPickedIds.Should().ContainSingle();
        }
        finally
        {
            PaidFeatureGate.SerialPrompt = prompt;
            foreach (var owned in window.OwnedWindows.ToList())
                owned.Close();
            window.Close();
            UiShot.Pump();
            companyProp.SetValue(null, savedCompany);
            (UserPreferences.Instance.LastKnownPlanName, UserPreferences.Instance.StandardPlanCompanyKey) = savedPlan;
            ServerAddons.DirOverride = null;
            ServerAddons.ResetMemory();
        }
    }
}
