using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-11 (просьба владельца «в каталоге сделай возможным отключение показа по категориям»): пункт «По категориям» в меню вида каталога
/// (кнопка рядом со строкой поиска). Проверяется: пункт переключает ту же настройку CatalogGroupByCategory и сразу убирает/возвращает заголовки категорий,
/// отметка в меню следует за настройкой (в том числе при смене из «Настроек»), а на 1024×640 (и в узкой колонке каталога) кнопки строки поиска и пункты меню не налезают друг на друга.</summary>
[Collection("UiScenarios")]
public sealed class CatalogGroupByCategoryMenuUiTests : IDisposable
{
    private readonly bool _before = UserPreferences.Instance.CatalogGroupByCategory;
    private readonly CatalogViewMode _mode = UserPreferences.Instance.CatalogViewMode;

    public void Dispose()
    {
        UserPreferences.Instance.CatalogGroupByCategory = _before;
        UserPreferences.Instance.CatalogViewMode = _mode;
    }

    private static void AddShop(List<CatalogProductTileVm> items)
    {
        items[0].Category = "Сухофрукты";
        items[1].Category = "Бакалея";
        items[2].Category = "Сухофрукты";
        items[3].Category = "Электроника";
    }

    private static Flyout OpenMenu(CatalogListFixture.Built built)
    {
        var button = built.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CatalogViewButton");
        var flyout = (Flyout)button.Flyout!;
        flyout.ShowAt(button);
        UiShot.Settle(6);
        return flyout;
    }

    private static Button MenuItem(Flyout flyout) =>
        ((Control)flyout.Content!).GetVisualDescendants().OfType<Button>().Single(b => b.Name == "GroupByCategoryItem");

    [AvaloniaFact]
    public async Task MenuItem_TogglesSetting_AndRebuildsCatalog_AndCheckFollowsSetting()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.SetCatalogGroupByCategory(true);
        var built = CatalogListFixture.Create(1024, 640, 0, null, AddShop);
        try
        {
            built.Window.Show();
            UiShot.Settle(8);
            built.Vm.IsGroupedByCategory.Should().BeTrue("по умолчанию каталог разделён по категориям");

            var flyout = OpenMenu(built);
            var item = MenuItem(flyout);
            var check = item.GetVisualDescendants().OfType<Avalonia.Controls.PathIcon>().Single(p => p.Name == "GroupByCategoryCheckIcon");
            check.IsVisible.Should().BeTrue("настройка включена — в меню отметка");

            item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(6);
            UserPreferences.Instance.CatalogGroupByCategory.Should().BeFalse("пункт меню выключил ту же настройку, что и «Настройки → Экран»");
            built.Vm.IsGroupedByCategory.Should().BeFalse("каталог сразу перестроен без заголовков");
            built.Vm.GroupByCategoryOn.Should().BeFalse();
            check.IsVisible.Should().BeFalse("отметка в меню снята");

            // настройку поменяли из «Настроек» — отметка в меню и каталог следуют за ней
            UserPreferences.SetCatalogGroupByCategory(true);
            UiShot.Settle(6);
            built.Vm.IsGroupedByCategory.Should().BeTrue();
            check.IsVisible.Should().BeTrue();

            item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(6);
            UserPreferences.Instance.CatalogGroupByCategory.Should().BeFalse("повторное нажатие снова выключает");
            flyout.Hide();
        }
        finally
        {
            built.Dispose();
        }
    }

    /// <summary>Правило «поля не налезают»: 1024×640 — окно целиком и узкая колонка каталога (~60 % ширины), ru / ky / uz / en / tr.</summary>
    [AvaloniaTheory]
    [InlineData(1024.0, 640.0, AppLanguage.Russian)]
    [InlineData(1024.0, 640.0, AppLanguage.Kyrgyz)]
    [InlineData(1024.0, 640.0, AppLanguage.Uzbek)]
    [InlineData(620.0, 640.0, AppLanguage.Russian)]
    [InlineData(620.0, 640.0, AppLanguage.Kyrgyz)]
    [InlineData(620.0, 640.0, AppLanguage.Uzbek)]
    [InlineData(620.0, 640.0, AppLanguage.English)]
    [InlineData(620.0, 640.0, AppLanguage.Turkish)]
    public async Task SearchRowAndMenu_DoNotOverlap_At1024x640(double width, double height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var built = CatalogListFixture.Create(width, height, 0, null, AddShop);
        try
        {
            built.Window.Show();
            UiShot.Settle(8);
            var tag = $"({width}x{height} {lang})";

            var row = built.View.GetVisualDescendants().OfType<Grid>().First(g => g.Classes.Contains("catalog-search-row"));
            var cells = row.Children.Where(c => c.IsVisible).ToList();
            cells.Should().HaveCountGreaterThanOrEqualTo(3, tag);
            foreach (var c in cells)
            {
                c.Bounds.Left.Should().BeGreaterThanOrEqualTo(-0.5, tag);
                c.Bounds.Right.Should().BeLessThanOrEqualTo(row.Bounds.Width + 0.5, $"{c.GetType().Name} не выходит за строку {tag}");
            }
            for (var i = 0; i < cells.Count; i++)
                for (var j = i + 1; j < cells.Count; j++)
                    cells[i].Bounds.Intersects(cells[j].Bounds.Deflate(0.5)).Should().BeFalse($"элементы строки поиска {i} и {j} не налезают {tag}");
            row.Bounds.Right.Should().BeLessThanOrEqualTo(built.View.Bounds.Width + 0.5, tag);

            var flyout = OpenMenu(built);
            var menu = (Control)flyout.Content!;
            var item = MenuItem(flyout);
            menu.Bounds.Width.Should().BeLessThanOrEqualTo(width, $"меню вида влезает по ширине {tag}");
            var content = (StackPanel)item.Content!;
            var parts = content.Children.Where(c => c.IsVisible).ToList();
            for (var i = 0; i < parts.Count; i++)
            {
                parts[i].Bounds.Right.Should().BeLessThanOrEqualTo(item.Bounds.Width + 0.5, $"часть пункта «По категориям» не обрезана {tag}");
                for (var j = i + 1; j < parts.Count; j++)
                    parts[i].Bounds.Intersects(parts[j].Bounds.Deflate(0.5)).Should().BeFalse($"значок, подпись и отметка пункта не налезают {tag}");
            }
            var label = content.Children.OfType<TextBlock>().Single();
            label.Text.Should().NotBeNullOrWhiteSpace(tag);
            label.Bounds.Width.Should().BeGreaterThanOrEqualTo(label.DesiredSize.Width - 0.5, $"подпись пункта целиком, без многоточия {tag}");
            flyout.Hide();
        }
        finally
        {
            built.Dispose();
        }
    }
}
