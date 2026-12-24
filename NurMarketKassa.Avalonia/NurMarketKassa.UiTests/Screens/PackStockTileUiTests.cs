using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-21 (баг «5.75 шт»: 6 комплектов по 4 шт, продали 1 шт): товар «поштучно из упаковки» показывает остаток «5 уп. + 3 шт», а не «5.75 шт»;
/// подпись не обрезается ни в списке (узком и широком), ни в плитке на ru / ky / uz (самый длинный вариант — «12 таңгак + 11 даана»). Остаток (Quantity) остаётся в упаковках.</summary>
[Collection("UiScenarios")]
public sealed class PackStockTileUiTests
{
    public static IEnumerable<object[]> Cases() =>
        new[] { 500.0, 650, 1000 }.SelectMany(w => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }.Select(l => new object[] { w, l }));

    private static void AddTiles(List<CatalogProductTileVm> items)
    {
        foreach (var (id, title, qty, perPack) in new[]
                 {
                     ("k1", "Свечи зажигания DENSO SK20HR11 3421", 5.75, 4),
                     ("k2", "Болты М8 в пачке", 12 + 11 / 12d, 12),
                 })
        {
            var tile = new CatalogProductTileVm(id, title, "3800.00 сом", false)
            {
                Barcode = "47000000" + id, Unit = "шт", Quantity = qty,
                PieceOption = new ProductPackageOption { Id = "pk" + id, Name = "штука", QuantityInPackage = perPack, Unit = "шт", PieceUnitPrice = 950 },
            };
            ProductUnitNormalizer.ApplyToTile(tile);
            items.Add(tile);
        }
    }

    private static bool FitsWithoutEllipsis(TextBlock t)
    {
        var typeface = new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch);
        var need = new FormattedText(t.Text ?? "", CultureInfo.CurrentUICulture, t.FlowDirection, typeface, t.FontSize, null).Width;
        return t.Bounds.Width >= need - 1;
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task List_PackStock_ShowsPacksAndPieces_AndNotClipped(double width, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var built = CatalogListFixture.Create(width, 700, 0, null, AddTiles);
        try
        {
            using var _ = UiShot.Render(built.Window);
            var list = built.View.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "TableListBox");
            list.IsEffectivelyVisible.Should().BeTrue();

            var packs = PackStockText.PacksWord;
            // 2026-12-21: в списке фикстуры ещё 4 обычных товара — берём только два товара «из упаковки»
            var stocks = list.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("tbl-stock") && t.IsEffectivelyVisible && t.DataContext is CatalogProductTileVm { PieceOption: not null }).ToList();
            stocks.Should().HaveCount(2);
            foreach (var t in stocks)
            {
                t.Text.Should().Contain(packs).And.NotContain("5.75").And.NotContain("5,75", "остаток в упаковках не показываем дробью со словом «шт»");
                FitsWithoutEllipsis(t).Should().BeTrue($"«{t.Text}» не обрезается ({width}, {lang}); ширина {t.Bounds.Width:0}");
            }
        }
        finally
        {
            built.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task Tile_PackStock_NotClipped(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var built = CatalogListFixture.Create(1400, 800, 0, null, AddTiles);
        try
        {
            built.Vm.SetViewMode(CatalogViewMode.Cards);
            using var _ = UiShot.Render(built.Window);
            var cards = built.View.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "CardsListBox");
            cards.IsEffectivelyVisible.Should().BeTrue();

            var packs = PackStockText.PacksWord;
            var texts = cards.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && (t.Text ?? "").Contains(packs)).ToList();
            texts.Should().NotBeEmpty("подпись остатка плитки — в упаковках");
            foreach (var t in texts)
            {
                FitsWithoutEllipsis(t).Should().BeTrue($"«{t.Text}» не обрезается в плитке ({lang}); ширина {t.Bounds.Width:0}");
                var tile = t.GetVisualAncestors().OfType<Button>().FirstOrDefault();
                if (tile is not null)
                    t.Bounds.Width.Should().BeLessThanOrEqualTo(tile.Bounds.Width + 0.5);
            }
        }
        finally
        {
            built.Dispose();
        }
    }
}
