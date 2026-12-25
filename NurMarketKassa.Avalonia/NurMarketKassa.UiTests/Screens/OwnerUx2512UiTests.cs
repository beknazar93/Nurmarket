using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-25 (упрощение программы владельца, сравнение с UMAG п. 1): готовый период «3 месяца» и «По дням ▾» в «Продажах и финансах».
/// Снимки для глаз (не эталоны): %TEMP%\nurmarket-tests\ui-actual\owner-ux-2512-*.png.</summary>
[Collection("UiScenarios")]
public sealed class OwnerUx2512UiTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static void Save(Window w, string name)
    {
        using var shot = UiShot.Render(w);
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, $"owner-ux-2512-{name}.png"), data.ToArray());
    }

    [AvaloniaTheory]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1024, 600, UiTheme.Touch, AppLanguage.Kyrgyz)]
    public async Task SalesFinance_QuarterPreset_And_DayTotals(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var finance = TestHost.Services.GetRequiredService<FinanceWindow>();
        typeof(FinanceWindow).GetMethod("AsSalesAndFinance", Flags)!.Invoke(finance, null);
        var tag = $"{w}x{h}-{theme}-{lang}";
        try
        {
            using var _ = UiShot.Render(finance, new UiSize(w, h));
            UiShot.Settle(10);
            var quarter = finance.GetVisualDescendants().OfType<RadioButton>().Single(r => Equals(r.Tag, "Quarter"));
            quarter.Content.Should().Be(Tr.T("3 месяца", "3 ай", "3 months", "3 ay", "3 oy"));
            quarter.IsEffectivelyVisible.Should().BeTrue(tag);

            var sales = (SalesWindow)typeof(FinanceWindow).GetField("_mergedSales", Flags)!.GetValue(finance)!;
            var today = ServerClock.Today;
            var rows = new List<SalesWindow.SaleItem>
            {
                new() { Id = "a", ReceiptNumber = "1", Status = "paid", CreatedAt = today.AddHours(10), TotalAmount = 100m },
                new() { Id = "b", ReceiptNumber = "2", Status = "paid", CreatedAt = today.AddHours(11), TotalAmount = 250.5m },
                new() { Id = "c", ReceiptNumber = "3", Status = "paid", CreatedAt = today.AddDays(-1).AddHours(9), TotalAmount = 40m },
            };
            typeof(SalesWindow).GetMethod("ShowFromFinance", Flags)!.Invoke(sales, new object[] { rows, today.AddDays(-1), today, false });
            UiShot.Settle(10);

            var totals = (System.Collections.IEnumerable)typeof(SalesWindow).GetMethod("DayTotals", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { rows })!;
            totals.Cast<object>().Count().Should().Be(2, "по строке на день");

            var button = finance.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SalesDayTotals");
            button.IsEffectivelyVisible.Should().BeTrue(tag);
            var flyout = (Flyout)button.Flyout!;
            flyout.ShowAt(button);
            UiShot.Settle(6);
            var host = (StackPanel)((ScrollViewer)flyout.Content!).Content!;
            var texts = host.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            texts.Should().Contain(MoneyText.SomOf(350.5m), "сумма сегодняшних чеков");
            texts.Should().Contain(MoneyText.SomOf(390.5m), "всего за период");
            texts.Should().Contain("2").And.Contain("3");
            Save(finance, "days-" + tag);
            flyout.Hide();
        }
        finally
        {
            finance.Close();
            UiShot.Pump();
        }
    }
}
