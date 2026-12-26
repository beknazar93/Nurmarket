using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-25 (упрощение программы владельца, волна 2, п. 2): «Колонки ▾» у таблицы товаров «Склада» (общий OwnerColumnsMenu, owner-columns.json)
/// и готовые «Вчера» / «3 месяца» (OwnerPeriodPresets) в «Прибыли и деньгах», «Бонусах», «Скидках», отчётах по сотрудникам.
/// Снимки для глаз: %TEMP%\nurmarket-tests\ui-actual\owner-ux2-*.png.</summary>
[Collection("UiScenarios")]
public sealed class OwnerUx2ColumnsPeriodsUiTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public OwnerUx2ColumnsPeriodsUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    private static void Save(Window w, string name)
    {
        using var shot = UiShot.Render(w);
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, $"owner-ux2-{name}.png"), data.ToArray());
    }

    [AvaloniaTheory]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1024, 600, UiTheme.Touch, AppLanguage.Kyrgyz)]
    public async Task Warehouse_Columns_HideAndRemembered(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        OwnerColumnPrefs.ResetForTests();
        var wh = TestHost.Services.GetRequiredService<WarehouseWindow>();
        var tag = $"{w}x{h}-{theme}-{lang}";
        try
        {
            using var _ = UiShot.Render(wh, new UiSize(w, h));
            UiShot.Settle(10, 30);
            var button = wh.ProductsColumnsButton!;
            button.Should().NotBeNull();
            button.IsEffectivelyVisible.Should().BeTrue(tag);
            button.Bounds.Height.Should().Be(44, "высота по токену NurHeightControl");
            var grid = wh.GetVisualDescendants().OfType<DataGrid>().First(g => g.Name == "ProductsGrid");
            var price = grid.Columns.Single(c => c.SortMemberPath == "PriceValue");
            price.IsVisible.Should().BeTrue();

            var flyout = (Flyout)button.Flyout!;
            flyout.ShowAt(button);
            UiShot.Settle(6);
            var panel = (StackPanel)((ScrollViewer)flyout.Content!).Content!;
            var boxes = panel.Children.OfType<CheckBox>().ToList();
            boxes.Should().HaveCountGreaterThanOrEqualTo(3, "код, цена, остаток (+ себестоимость по правам)");
            // 2026-12-26 (живая проверка владельца): надписи галочек — названия колонок на языке программы, не ключи (CodeDisplay, PriceValue…)
            foreach (var b in boxes)
                (b.Content?.ToString() ?? "").Should().NotBe(b.Tag?.ToString(), tag + " надпись галочки не должна быть ключом колонки");
            foreach (var b in boxes) // 2026-12-26: галочка = колонка видна на самом деле (в узкой таблице «Код» спрятан — галочка снята)
                b.IsChecked.Should().Be(grid.Columns.Single(c => Equals(c.SortMemberPath, b.Tag)).IsVisible, tag + " галочка " + b.Tag);
            // 2026-12-26 (аудит владельца): в узкой таблице «Код / штрихкод» не помещается — его пункт недоступен, причина в надписи.
            var code = boxes.Single(b => Equals(b.Tag, "CodeDisplay"));
            if (grid.Classes.Contains("row-compact"))
            {
                code.IsEnabled.Should().BeFalse(tag + " «Код» не помещается");
                ((string)code.Content!).Should().Contain(OwnerColumnsMenu.NoRoomText, tag);
                grid.Columns.Single(c => c.SortMemberPath == "CodeDisplay").IsVisible.Should().BeFalse(tag);
            }
            else
            {
                code.IsEnabled.Should().BeTrue(tag);
            }
            if (w <= 1024)
                grid.Classes.Contains("row-compact").Should().BeTrue("на 1024 таблица узкая " + tag);
            var box = boxes.Single(b => Equals(b.Tag, "PriceValue"));
            box.IsChecked = false;
            UiShot.Settle(6);
            price.IsVisible.Should().BeFalse(tag + " снятая галочка прячет колонку");
            Save(wh, "warehouse-columns-" + tag);

            OwnerColumnPrefs.ResetForTests();
            OwnerColumnPrefs.IsHidden(WarehouseWindow.ProductsColumnsKey, "PriceValue").Should().BeTrue("выбор запоминается в файле");

            panel.Children.OfType<Button>().Single(b => b is not CheckBox).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(6);
            price.IsVisible.Should().BeTrue("«Показать все» возвращает колонку");
            // 2026-12-26 (владелец: «Показать все не работает»): узкая таблица прятала «Код» сама — теперь «все» значит все, и галочка это показывает
            var code = grid.Columns.Single(c => c.SortMemberPath == "CodeDisplay");
            code.IsVisible.Should().BeTrue(tag + " «Показать все» показывает и «Код», который окно прятало в узкой таблице");
            boxes.Single(b => Equals(b.Tag, "CodeDisplay")).IsChecked.Should().BeTrue(tag);
            flyout.Hide();
            flyout.ShowAt(button);
            UiShot.Settle(6);
            boxes = panel.Children.OfType<CheckBox>().ToList();
            boxes.Should().OnlyContain(b => b.IsChecked == true, tag + " после «Показать все» все галочки стоят и совпадают с таблицей");
            flyout.Hide();
        }
        finally
        {
            OwnerColumnPrefs.Reset(WarehouseWindow.ProductsColumnsKey);
            OwnerColumnPrefs.Reset(WarehouseWindow.ProductsColumnsKey + "!shown"); // 2026-12-26: явный выбор «показать» не переносится в следующий случай
            wh.Close();
            UiShot.Pump();
        }
    }

    private static List<Button> Segs(Window w) => w.GetVisualDescendants().OfType<Button>().ToList();

    private static string? Text(Button b) => b.Content as string ?? (b.Content as TextBlock)?.Text;

    [AvaloniaTheory]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1024, 600, UiTheme.Touch, AppLanguage.Kyrgyz)]
    public async Task Reports_Have_Yesterday_And_Quarter_Presets(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var yesterday = OwnerPeriodPresets.Label(OwnerPeriodPresets.Yesterday);
        var quarter = OwnerPeriodPresets.Label(OwnerPeriodPresets.Quarter);
        var tag = $"{w}x{h}-{theme}-{lang}";
        foreach (var (make, name, labels) in new (Func<Window>, string, string[])[]
                 {
                     (() => new ProfitCashReconcileWindow(), "profitcash", [yesterday]),
                     (() => new BonusAnalyticsWindow(), "bonus", [yesterday]),
                     (() => new DiscountsReportWindow(), "discounts", [quarter]),
                     (() => new StaffReportsWindow(), "staff", [quarter]),
                 })
        {
            var window = make();
            try
            {
                using var _ = UiShot.Render(window, new UiSize(w, h));
                UiShot.Settle(8, 30);
                foreach (var label in labels)
                {
                    var seg = Segs(window).FirstOrDefault(b => Text(b) == label);
                    seg.Should().NotBeNull($"{name}: «{label}» {tag}");
                    seg!.IsEffectivelyVisible.Should().BeTrue($"{name}: «{label}» {tag}");
                    var right = seg.TranslatePoint(new Avalonia.Point(seg.Bounds.Width, 0), window)!.Value.X;
                    right.Should().BeLessThanOrEqualTo(w + 1, $"{name}: «{label}» помещается по ширине {tag}");
                }
                // Нажатие — период выбран.
                var first = Segs(window).First(b => Text(b) == labels[0]);
                first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                UiShot.Settle(6, 30);
                var period = (string)window.GetType().GetField("_period", Flags)!.GetValue(window)!;
                period.Should().Be(labels[0] == yesterday ? OwnerPeriodPresets.Yesterday : OwnerPeriodPresets.Quarter, name);
                Save(window, $"periods-{name}-{tag}");
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
    }

    [Fact]
    public void PeriodPresets_Bounds()
    {
        var today = new DateTime(2026, 12, 25, 15, 0, 0);
        OwnerPeriodPresets.Bounds(OwnerPeriodPresets.Yesterday, today).Should().Be((new DateTime(2026, 12, 24), new DateTime(2026, 12, 24)));
        OwnerPeriodPresets.Bounds(OwnerPeriodPresets.Quarter, today).Should().Be((new DateTime(2026, 9, 27), new DateTime(2026, 12, 25)));
    }
}
