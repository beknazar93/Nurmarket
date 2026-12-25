using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-25 (модуль «Закупки», сравнение с UMAG п. 4): массовые действия в «Закупки → Приём товара» на 1024×600 (ru, ky, uz):
/// галочки строк, панель над таблицей не выходит за окно, «= Наценка %» меняет выбранные, «↶ Отменить» возвращает, «Ценники выбранным» — только отмеченные.
/// Без модуля — ни одной галочки (приёмка как раньше).</summary>
[Collection("UiScenarios")]
public sealed class ReceivingBulkUiTests
{
    public static IEnumerable<object[]> Langs() => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }.Select(l => new object[] { l });

    private static List<CatalogProductTileVm> Seed()
    {
        var saved = CatalogCacheService.Products.ToList();
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.Add(new CatalogProductTileVm("rb1", "Вода питьевая 0,5 л", "30 сом", false) { Barcode = "4600000000011", Unit = "шт", Quantity = 10, PurchasePrice = 20 });
        CatalogCacheService.Products.Add(new CatalogProductTileVm("rb2", "Сахар-рафинад 1 кг", "60 сом", false) { Barcode = "4600000000028", Unit = "шт", Quantity = 4, PurchasePrice = 50 });
        return saved;
    }

    private static ReceivePrefill Prefill() => new(null, null, null, null, new[] { ("rb1", "Вода питьевая 0,5 л", "шт", 12.0, (double?)null), ("rb2", "Сахар-рафинад 1 кг", "шт", 3.0, (double?)null) });

    private static List<CheckBox> RowChecks(Window w) => w.GetVisualDescendants().OfType<CheckBox>().Where(c => Equals(c.Tag, "rcv-bulk-check")).ToList();

    private static T Named<T>(Window w, string name) where T : Control => w.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    [AvaloniaTheory]
    [MemberData(nameof(Langs))]
    public async Task Bulk_bar_fits_applies_markup_undoes_and_prints_only_selected(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var saved = Seed();
        var got = new List<(string Id, string? Code, int Copies)>();
        WarehouseWindow.LabelsRequestOverride = (_, items) => got.AddRange(items ?? []);
        ReceivingBulkFeature.ForTests = true;
        var window = new PurchasesWindow();
        var tag = lang.ToString();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1024, 600));
            window.OpenReceive(Prefill());
            UiShot.Settle(14);

            var checks = RowChecks(window);
            checks.Should().HaveCount(2, tag);
            Named<Border>(window, "ReceiveBulkBar").IsVisible.Should().BeFalse("ничего не отмечено — панели нет");
            foreach (var c in checks)
                c.IsChecked = true;
            UiShot.Settle(6);
            var bar = Named<Border>(window, "ReceiveBulkBar");
            bar.IsEffectivelyVisible.Should().BeTrue(tag);
            Rect Box(Control c) => new(c.TranslatePoint(default, window)!.Value, c.Bounds.Size);
            foreach (var b in bar.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
                Box(b).Right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 0.5, $"«{UiDrive.LabelOf(b)}» не за краем окна ({tag})");

            Named<TextBox>(window, "ReceiveBulkValue").Text = "100";
            UiDrive.Click(window, Named<Button>(window, "ReceiveBulkMarkup"));
            UiShot.Settle(6);
            var undo = Named<Button>(window, "ReceiveBulkUndo");
            undo.IsEffectivelyVisible.Should().BeTrue("после действия можно отменить");
            UiDrive.AllText(window).Should().Contain(lang == AppLanguage.Russian ? "Цена продажи изменилась у 2" : "2", tag);

            UiDrive.Click(window, undo);
            UiShot.Settle(6);
            Named<Button>(window, "ReceiveBulkUndo").IsVisible.Should().BeFalse("отменять больше нечего");

            // «Ценники выбранным» — только отмеченная строка
            RowChecks(window)[1].IsChecked = false;
            UiShot.Settle(4);
            UiDrive.Click(window, Named<Button>(window, "ReceiveBulkLabels"));
            UiShot.Settle(8);
            got.Should().Equal(new (string, string?, int)[] { ("rb1", "4600000000011", 12) }, tag);
        }
        finally
        {
            ReceivingBulkFeature.ForTests = null;
            WarehouseWindow.LabelsRequestOverride = null;
            foreach (var owned in window.OwnedWindows.ToList())
                owned.Close();
            window.Close();
            UiShot.Pump();
            CatalogCacheService.Products.Clear();
            CatalogCacheService.Products.AddRange(saved);
        }
    }

    [AvaloniaFact]
    public async Task Without_module_no_checkboxes()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var saved = Seed();
        ReceivingBulkFeature.ForTests = false;
        var window = new PurchasesWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1024, 600));
            window.OpenReceive(Prefill());
            UiShot.Settle(12);
            RowChecks(window).Should().BeEmpty("без модуля «Закупки» приёмка как раньше");
            window.GetVisualDescendants().OfType<CheckBox>().Any(c => c.Name == "ReceiveBulkAll").Should().BeFalse();
        }
        finally
        {
            ReceivingBulkFeature.ForTests = null;
            window.Close();
            UiShot.Pump();
            CatalogCacheService.Products.Clear();
            CatalogCacheService.Products.AddRange(saved);
        }
    }
}
