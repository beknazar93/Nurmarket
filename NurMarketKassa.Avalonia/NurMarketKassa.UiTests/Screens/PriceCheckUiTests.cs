using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (задача «проверка цены без чека»): плитка в меню ☰ открывает окно; штрихкод + Enter — цена крупно, название — список на выбор;
/// чек не меняется; на 1024×600 ничего не обрезано и не налезает.</summary>
[Collection("UiScenarios")]
public sealed class PriceCheckUiTests
{
    public PriceCheckUiTests() => TestHost.Ensure();

    private static void Fits(Window dialog, string tag)
    {
        dialog.Bounds.Height.Should().BeLessThanOrEqualTo(600, tag);
        TextClipChecker.Find(dialog, "price-check", tag).Should().BeEmpty($"текст не обрезан ({tag})");
        var items = OverlapProbe.Collect(dialog).ToList();
        var overlaps = from i in Enumerable.Range(0, items.Count)
                       from j in Enumerable.Range(i + 1, items.Count - i - 1)
                       where items[i].Rect.Intersect(items[j].Rect) is { Width: > 1.5, Height: > 1.5 }
                       select items[i].Name + " × " + items[j].Name;
        overlaps.Should().BeEmpty($"элементы не налезают ({tag})");
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task MenuTile_ScanAndName_ShowThePrice_AndTheReceiptStaysUntouched(AppLanguage language)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, language);
        var saved = CatalogCacheService.Products.ToList();
        var main = TestHost.Services.GetRequiredService<MainWindow>();
        UiRobot.Reset(main);
        using var guard = UiRobot.Guard();
        PriceCheckDialog? dialog = null;
        try
        {
            using var shown = UiShot.Render(main, new UiSize(1024, 600));
            main.Activate();
            UiShot.Settle(10, 40);
            var vm = (MainWindowViewModel)main.DataContext!;
            // каталог — после показа окна кассы: оно само подгружает товары и заменило бы подложенные
            CatalogCacheService.Products.Clear();
            CatalogCacheService.Products.Add(new CatalogProductTileVm("pc1", "Молоко пастеризованное «Простоквашино» 3,2 % 930 мл в бутылке", "95.50 сом", false)
            {
                Barcode = "4600000000028", Unit = "шт", Quantity = 12, WholesalePrice = 80, DiscountPercent = 5,
            });
            CatalogCacheService.Products.Add(new CatalogProductTileVm("pc2", "Молоко топлёное 4 % 450 мл", "70 сом", false) { Unit = "шт", Quantity = 3 });
            var lines = vm.Basket.Lines.Count;
            vm.Toolbar.ToggleSideMenuCommand.Execute(null);
            UiShot.Settle(10, 40);
            var tile = main.GetVisualDescendants().OfType<Button>().Single(b => b.Name is "MiPriceCheck" or "OldPriceCheckButton" && b.IsEffectivelyVisible);
            tile.BringIntoView();
            UiShot.Settle(4, 30);
            UiDrive.Click(main, tile);
            UiShot.Settle(10, 40);
            dialog = main.OwnedWindows.OfType<PriceCheckDialog>().Single();
            var box = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PriceCheckBox");
            TextBlock Block(string name) => dialog.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == name);
            Fits(dialog, "пусто " + language);

            void Enter(string text)
            {
                box.Text = text;
                box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = box });
                UiShot.Settle(8, 30);
            }

            Enter("4600000000028");
            Block("PriceCheckPrice").Text.Should().Be(MoneyText.Som(95.5m));
            Block("PriceCheckPrice").IsEffectivelyVisible.Should().BeTrue();
            Fits(dialog, "скан " + language);

            Enter("молоко");
            var matches = dialog.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "PriceCheckMatches").Children.OfType<Button>().ToList();
            matches.Should().HaveCount(2);
            Fits(dialog, "список " + language);
            UiDrive.Click(dialog, matches[1]);
            UiShot.Settle(6, 30);
            Block("PriceCheckPrice").Text.Should().Be(MoneyText.Som(70m));

            Enter("щъыхзжэ");
            UiShot.Settle(10, 40);
            Block("PriceCheckPrice").IsEffectivelyVisible.Should().BeFalse();
            Block("PriceCheckStatus").IsEffectivelyVisible.Should().BeTrue();
            vm.Basket.Lines.Count.Should().Be(lines, "проверка цены ничего не добавляет в чек");
        }
        finally
        {
            dialog?.Close();
            UiShot.Settle(4, 30);
            CatalogCacheService.Products.Clear();
            CatalogCacheService.Products.AddRange(saved);
            UiRobot.CloseTill(main);
        }
    }
}
