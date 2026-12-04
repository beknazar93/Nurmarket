using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (правка цены на кассе по праву): окно новой цены и кнопка «Изменить цену товара» в окне «Скидка на позицию» —
/// помещаются на 1024×600, ничего не налезает; без разрешения кнопки в окне скидки нет.</summary>
[Collection("UiScenarios")]
public sealed class LinePriceUiTests
{
    public LinePriceUiTests() => TestHost.Ensure();

    private static void Fits(Window dialog, int width, int height, string tag)
    {
        dialog.Bounds.Height.Should().BeLessThanOrEqualTo(height, tag);
        dialog.Bounds.Width.Should().BeLessThanOrEqualTo(width, tag);
        TextClipChecker.Find(dialog, "line-price", tag).Should().BeEmpty($"текст не обрезан ({tag})");
        var items = OverlapProbe.Collect(dialog);
        var overlaps = from a in items.Select((v, i) => (v, i))
                       from b in items.Select((v, i) => (v, i))
                       where a.i < b.i && a.v.Rect.Intersect(b.v.Rect) is { Width: > 1.5, Height: > 1.5 }
                       select a.v.Name + " × " + b.v.Name;
        overlaps.Should().BeEmpty($"элементы не налезают ({tag})");
    }

    [AvaloniaTheory]
    [InlineData(1024, 600, AppLanguage.Russian)]
    [InlineData(1024, 600, AppLanguage.Kyrgyz)]
    [InlineData(1024, 600, AppLanguage.Uzbek)]
    public async Task PriceDialog_AndDiscountDialogButton_FitTheSmallScreen(int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var owner = new Window();
        using var shown = UiShot.Render(owner, new UiSize(width, height));
        var tag = $"{width}x{height} {lang}";

        var price = new LinePriceDialog("Молоко пастеризованное «Простоквашино» 3,2 % 930 мл в бутылке", 125.5, 150);
        var discount = TestHost.Services.GetRequiredService<OrderDiscountDialog>();
        discount.SetItemMode("Молоко пастеризованное «Простоквашино» 3,2 % 930 мл в бутылке", null, null);
        discount.SetPreviewBase(251);
        try
        {
            _ = price.ShowDialog<bool>(owner);
            UiShot.Settle(8);
            price.PriceBox.Text.Should().StartWith("150", "строку уже меняли — в поле цена товара, чтобы вернуть одним нажатием");
            Fits(price, width, height, "цена " + tag);
            price.Close(false);
            UiShot.Settle(3);

            _ = discount.ShowDialog<bool?>(owner);
            UiShot.Settle(8);
            Button? Change() => discount.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "ChangePriceButton" && b.IsEffectivelyVisible);
            Change().Should().BeNull("без разрешения кнопки цены нет");
            discount.OfferPriceChange();
            UiShot.Settle(6);
            Change().Should().NotBeNull();
            Fits(discount, width, height, "скидка " + tag);
            UiDrive.Click(discount, Change()!);
            discount.PriceRequested.Should().BeTrue();
        }
        finally
        {
            price.Close();
            discount.Close();
            owner.Close();
            UiShot.Pump();
        }
    }
}
