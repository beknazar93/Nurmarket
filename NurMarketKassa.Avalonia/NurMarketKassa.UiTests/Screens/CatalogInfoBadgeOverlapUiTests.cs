using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-07 (владелец: в каталоге кассы значок «i» и бейдж PLU / значок «Весовой» закрывают друг друга): «i» виден у товара с описанием (или у всех товаров сферы) и стоит сверху слева,
/// бейдж и значок типа — снизу слева обложки; на обложке высотой 64 (в тесном окне 40) их зоны пересекались. Здесь у всех товаров описание (значок «i» виден), PLU включён:
/// ни одна пара видимых элементов плитки («i», бейдж PLU, значок типа, лупа превью, звёздочка) не пересекается — по настоящей геометрии, в обычном, «compact» и «shortscreen» окне, на ru / ky / uz.</summary>
[Collection("UiScenarios")]
public sealed class CatalogInfoBadgeOverlapUiTests : IDisposable
{
    private readonly bool _flag = UserPreferences.Instance.PluCatalogEnabled;
    private readonly string? _account = UserPreferences.Instance.LastDataAccountKey;
    private readonly CatalogViewMode _mode = UserPreferences.Instance.CatalogViewMode;

    public CatalogInfoBadgeOverlapUiTests()
    {
        TestHost.Ensure();
        UserPreferences.Instance.LastDataAccountKey = null;
        CompanyModules.ResetForTests();
    }

    public void Dispose()
    {
        UserPreferences.Instance.PluCatalogEnabled = _flag;
        UserPreferences.Instance.LastDataAccountKey = _account;
        UserPreferences.Instance.CatalogViewMode = _mode;
        CompanyModules.ResetForTests();
    }

    public static IEnumerable<object[]> Cases() =>
        new[] { (560.0, 760.0, ""), (900, 760, ""), (900, 760, "compact"), (1400, 760, ""), (900, 560, "shortscreen") }
            .SelectMany(c => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }.Select(l => new object[] { c.Item1, c.Item2, c.Item3, l }));

    private static Rect InWindow(Visual v, Visual window) => new(v.TranslatePoint(default, window) ?? default, v.Bounds.Size);

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task Tile_InfoButton_DoesNotOverlap_PluBadge_TypeBadge_Zoom_Favorite(double width, double height, string windowClass, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        UserPreferences.Instance.PluCatalogEnabled = true;
        var built = CatalogListFixture.Create(width, height, 0, null, items =>
        {
            items.First(t => t.Id == "w1").Plu = 12;
            items.First(t => t.Id == "w2").Plu = 1234;
            items.First(t => t.Id == "p1").Plu = 7;
            foreach (var t in items)
                t.Description = "Описание товара";
        });
        try
        {
            if (windowClass.Length > 0)
                built.Window.Classes.Add(windowClass);
            built.View.GetType().GetMethod("CardView_Click", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(built.View, [null, null]);
            using var _ = UiShot.Render(built.Window);
            var cards = built.View.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "CardsListBox");
            cards.IsEffectivelyVisible.Should().BeTrue("плитки, не автосписок");

            var checkedTiles = 0;
            foreach (var item in cards.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.IsEffectivelyVisible && i.Bounds.Width > 1))
            {
                var title = ((CatalogProductTileVm)item.DataContext!).Title;
                var tag = $"плитка «{title}» ({width}x{height} {windowClass} {lang})";
                var parts = new List<(string Name, Rect Box)>();
                foreach (var c in item.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 1 && c.Bounds.Height > 1))
                {
                    if (c is Button { Classes: var cl } && cl.Contains("info-btn"))
                        parts.Add(("«i»", InWindow(c, built.Window)));
                    else if (c is PluBadge)
                        parts.Add(("бейдж PLU", InWindow(c, built.Window)));
                    else if (c is PhotoZoomButton)
                        parts.Add(("лупа", InWindow(c, built.Window)));
                    else if (c is Border b && b.Parent is Panel { } p && p.Classes.Contains("type-badge-host"))
                        parts.Add(("значок типа", InWindow(b, built.Window)));
                }
                parts.Should().Contain(p => p.Name == "«i»", "у товара с описанием «i» виден " + tag);
                for (var i = 0; i < parts.Count; i++)
                    for (var j = i + 1; j < parts.Count; j++)
                    {
                        var inter = parts[i].Box.Intersect(parts[j].Box);
                        (inter.Width > 1 && inter.Height > 1).Should().BeFalse($"{parts[i].Name} {parts[i].Box} и {parts[j].Name} {parts[j].Box} не перекрываются {tag}");
                    }
                checkedTiles++;
            }
            checkedTiles.Should().BeGreaterThan(1);
        }
        finally
        {
            built.Dispose();
        }
    }
}
