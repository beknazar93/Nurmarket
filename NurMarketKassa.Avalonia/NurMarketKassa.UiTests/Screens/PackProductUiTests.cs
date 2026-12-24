using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-21 (приёмка 1.18.15, В-1 / В-2): товар «поштучно из упаковки» (6 упаковок по 4 шт, закупка упаковки 400, продали 1 шт по 120).
/// «Списание»: у поля количества — «уп.» и подсказка с пересчётом в штуки. «Разбор товара»: прибыль 20 (а не −280), остаток «5 уп. + 3 шт», «хватит на 690 дн.» (23 шт при 1 шт за 30 дней).
/// Поля не налезают на 1024×600.</summary>
[Collection("UiScenarios")]
public sealed class PackProductUiTests : IDisposable
{
    // уникальное название на каждый экземпляр теста: история продаж в базе общая, повторная запись с тем же названием копила бы продажи
    private readonly string Title = "Свечи зажигания «Тест упаковки» " + Guid.NewGuid().ToString("N")[..8];
    // 2026-12-22 (повторный аудит 22.12, п. 7): «Разбор товара» ищет продажи по id товара — id тоже уникальный, иначе продажи соседних тестов складываются
    private readonly string Pid = "p-pack-ui-" + Guid.NewGuid().ToString("N")[..8];
    private readonly List<CatalogProductTileVm> _saved;
    private readonly CatalogProductTileVm _tile;

    public PackProductUiTests()
    {
        TestHost.Ensure();
        _saved = CatalogCacheService.Products.ToList();
        _tile = new CatalogProductTileVm(Pid, Title, "480.00 сом", false)
        {
            Barcode = "4700000077001", Unit = "шт", Quantity = 5.75, PurchasePrice = 400,
            PieceOption = new ProductPackageOption { Id = "pk-ui", Name = "штука", QuantityInPackage = 4, Unit = "шт", PieceUnitPrice = 120 },
        };
        CatalogCacheService.Products.Add(_tile);
        SoldLineItemsStore.AppendBackfill([(Pid, Title, 1.0, 120.0, DateTime.UtcNow.AddDays(-2))], "sale-pack-ui-" + Guid.NewGuid().ToString("N")[..8]);
    }

    public void Dispose()
    {
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
        ModalShell.WorkingAreaForTests = null;
    }

    [AvaloniaFact]
    public void ProductAnalytics_PackProduct_ProfitStockAndCoverAreInOneUnit()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        using var shotHost = UiShot.Render(owner, new UiSize(1024, 600));
        var window = new ProductAnalyticsWindow(Title, DateTime.Today.AddDays(-29), DateTime.Today, (_, _, _, _) => Task.FromResult(new BatchProfitReport()), showCost: true, batchesOn: false, productId: Pid);
        try
        {
            window.Show(owner);
            ProductAnalyticsBatchesUiTests.WaitLoaded(window);
            UiShot.Settle(8);
            var text = UiDrive.AllText(window);
            var ru = CultureInfo.CurrentCulture;
            text.Should().Contain(20m.ToString("N2", ru) + " сом", "прибыль: 120 − 1 шт × (400 / 4) = 20");
            text.Should().NotContain((-280m).ToString("N2", ru), "раньше штуки умножались на закупку целой упаковки");
            text.Should().Contain("5 уп. + 3 шт", "плитка «Остаток» и «остаток после» — упаковки и штуки, не «5,75»");
            text.Should().Contain("690", "остаток 23 шт при 1 шт за 30 дней хватит на 690 дней (раньше 172)");
            text.Should().Contain("Продано: 1 шт", "движение: продана одна штука (а не «0,25»)");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>2026-12-21 (ревью денег В-4): кроме штуки продали целую упаковку за 480 — она считается как 4 шт: выручка 600, прибыль 600 − 5 × 100 = 100 (раньше 400), продано «1 уп. + 1 шт».</summary>
    [AvaloniaFact]
    public void ProductAnalytics_PackProduct_WholePackSaleCountsAsAPack()
    {
        SoldLineItemsStore.AppendBackfill([(Pid, Title, 1.0, 480.0, DateTime.UtcNow.AddDays(-1))], "sale-pack-ui-" + Guid.NewGuid().ToString("N")[..8]);
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        using var shotHost = UiShot.Render(owner, new UiSize(1024, 600));
        var window = new ProductAnalyticsWindow(Title, DateTime.Today.AddDays(-29), DateTime.Today, (_, _, _, _) => Task.FromResult(new BatchProfitReport()), showCost: true, batchesOn: false, productId: Pid);
        try
        {
            window.Show(owner);
            ProductAnalyticsBatchesUiTests.WaitLoaded(window);
            UiShot.Settle(8);
            var text = UiDrive.AllText(window);
            var ru = CultureInfo.CurrentCulture;
            text.Should().Contain(100m.ToString("N2", ru) + " сом", "прибыль: 600 − (1 + 4) шт × 100 = 100");
            text.Should().Contain("Продано: 1 уп. + 1 шт", "движение: упаковка и штука");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.Uzbek)]
    public void WriteOff_PackProduct_NamesTheUnitAndConvertsToPieces_WithoutOverlap(AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var owner = new Window();
        ModalShell.WorkingAreaForTests = new Size(1024, 600);
        using var shotHost = UiShot.Render(owner, new UiSize(1024, 600));
        var dialog = new WriteOffDialog(new[] { _tile });
        try
        {
            dialog.Show(owner);
            UiShot.Settle(8);
            var hint = UiDrive.Find<TextBlock>(dialog, "QtyHint");
            hint.IsVisible.Should().BeTrue("у товара из упаковки под полем — единица и пересчёт");
            hint.Text.Should().Contain(PackStockText.PacksWord).And.Contain(PackStockText.PiecesWord);
            UiDrive.Find<TextBlock>(dialog, "QtyLabel").Text.Should().Contain(PackStockText.PacksWord, "у метки «Сколько списать» — единица «уп.»");

            UiDrive.Find<TextBox>(dialog, "QtyBox").Text = "3";
            UiShot.Settle(4);
            hint.Text.Should().Contain("12", "введено 3 упаковки — это 12 штук");

            FormFieldsOverlapUiTests.FindViolations(dialog, "writeoff-pack").Should().BeEmpty("поля и подписи не налезают на 1024×600");
            dialog.Bounds.Height.Should().BeLessThanOrEqualTo(600);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void WriteOff_OrdinaryProduct_HasNoPackHint()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var owner = new Window();
        using var shotHost = UiShot.Render(owner, new UiSize(1024, 600));
        var plain = new CatalogProductTileVm("p-plain-ui", "Гайка М8 обычная", "10.00 сом", false) { Barcode = "4700000077002", Unit = "шт", Quantity = 5 };
        var dialog = new WriteOffDialog(new[] { plain });
        try
        {
            dialog.Show(owner);
            UiShot.Settle(6);
            UiDrive.Find<TextBlock>(dialog, "QtyHint").IsVisible.Should().BeFalse();
            UiDrive.Find<TextBlock>(dialog, "QtyLabel").Text.Should().NotContain(PackStockText.PacksWord);
        }
        finally
        {
            dialog.Close();
        }
    }
}
