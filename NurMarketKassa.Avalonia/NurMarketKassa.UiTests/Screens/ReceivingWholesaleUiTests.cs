using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-27 (владелец: «при приёмке добавь возможность добавлять оптовую цену тоже»): в строке приёмки — необязательное поле «Оптовая цена» (кнопка «+ Опт. цена» раскрывает его).
/// «Склад → Приёмка» (карточки) и «Закупки → Приём товара» (таблица): поле не налезает на соседние, строка в окне, Enter идёт цена продажи → оптовая цена,
/// набранная цена попадает в строку, пустая — «не задана». 800×600 и 1024×600, ru / ky / uz.</summary>
[Collection("UiScenarios")]
public sealed class ReceivingWholesaleUiTests
{
    public static IEnumerable<object[]> Matrix()
    {
        foreach (var (w, h) in new[] { (800, 600), (1024, 600) })
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek })
            yield return [w, h, lang];
    }

    private static Rect RectIn(Visual v, Visual root) => new(v.TranslatePoint(default, root) ?? default, v.Bounds.Size);

    private static void Press(Window w, Key key, PhysicalKey physical)
    {
        w.KeyPress(key, RawInputModifiers.None, physical, null);
        w.KeyRelease(key, RawInputModifiers.None, physical, null);
        UiShot.Settle(6);
    }

    private static void NoOverlap(Visual scope, Visual root, string tag)
    {
        var boxes = scope.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 1 && c.Bounds.Height > 1
            && (c is TextBox { Tag: string } || Equals(c.Tag, "rcv-wholesale-add"))).ToList();
        for (var i = 0; i < boxes.Count; i++)
            for (var j = i + 1; j < boxes.Count; j++)
            {
                var inter = RectIn(boxes[i], root).Intersect(RectIn(boxes[j], root));
                (inter.Width > 1.5 && inter.Height > 1.5).Should().BeFalse($"поля строки не налезают друг на друга ({tag}): {boxes[i].Tag}/{boxes[j].Tag}");
            }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task WarehouseReceiving_WholesaleField_OpensWithoutOverlap_AndEnterWalksToIt(int w, int h, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        var oldSession = ReceivingWholesale.SessionOn;
        ReceivingWholesale.SessionOn = false;
        UiShot.Setup(UiTheme.Light, lang);
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        var tag = $"{w}x{h} {lang}";
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiDrive.Find<TabControl>(window, "WarehouseTabs").SelectedItem = UiDrive.Find<TabItem>(window, "ReceivingTabItem");
            UiShot.Settle(10);
            var vm = (WarehouseViewModel)window.DataContext!;
            vm.ReceivingLines.Clear();
            var line = new ReceivingLineVm { ProductId = "p1", Barcode = "4600000000019", ProductName = "Сок яблочный 1 л", Source = ReceivingSource.Warehouse, Quantity = 12, PurchasePrice = 64.5, SalePrice = 89, Unit = "шт" };
            vm.ReceivingLines.Add(line);
            UiShot.Settle(12);
            var card = RcvCards.Card(window, line);

            RcvCards.Expand(card); // 2026-12-11: «+ Опт. цена» — в раскрытой части строки
            card.GetVisualDescendants().OfType<TextBox>().Any(t => Equals(t.Tag, "wholesale") && t.IsEffectivelyVisible).Should().BeFalse($"пока не раскрыто — поля нет ({tag})");
            var add = card.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Tag, "rcv-wholesale-add") && b.IsEffectivelyVisible);
            add.Content.Should().Be(ReceivingWholesale.AddText);

            UiDrive.Click(window, add);
            UiShot.Settle(8);
            var wholesale = card.GetVisualDescendants().OfType<TextBox>().First(t => Equals(t.Tag, "wholesale") && t.IsEffectivelyVisible);
            add.IsEffectivelyVisible.Should().BeFalse("кнопка раскрытия уступила место полю");
            RectIn(wholesale, window).Right.Should().BeLessThanOrEqualTo(w + 0.5, $"поле в окне ({tag})");
            NoOverlap(card, window, tag);

            UiDrive.Type(window, wholesale, "55,5");
            line.WholesalePrice.Should().Be(55.5);
            line.SalePrice.Should().Be(89, "оптовая цена продажу не трогает");

            // Enter из цены продажи → оптовая цена
            var sale = card.GetVisualDescendants().OfType<TextBox>().First(t => Equals(t.Tag, "sale") && t.IsEffectivelyVisible);
            sale.Focus();
            UiShot.Settle(4);
            Press(window, Key.Enter, PhysicalKey.Enter);
            TopLevel.GetTopLevel(window)!.FocusManager!.GetFocusedElement().Should().BeSameAs(wholesale, $"Enter из «Цена продажи» ведёт в «Оптовая цена» ({tag})");

            // стёрли — «не задана»
            wholesale.Text = "";
            UiShot.Settle(4);
            line.WholesalePrice.Should().Be(0);
        }
        finally
        {
            ReceivingWholesale.SessionOn = oldSession;
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task PurchasesReceive_WholesaleField_OpensWithoutOverlap_AndKeepsThePrice(int w, int h, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        var oldSession = ReceivingWholesale.SessionOn;
        ReceivingWholesale.SessionOn = false;
        UiShot.Setup(UiTheme.Light, lang);
        var saved = CatalogCacheService.Products.ToList();
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.Add(new CatalogProductTileVm("pk1", "Вода питьевая 0,5 л", "30 сом", false) { Barcode = "4600000000011", Unit = "шт", Quantity = 10, PurchasePrice = 20 });
        var window = new PurchasesWindow();
        var tag = $"{w}x{h} {lang}";
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            window.OpenReceive(new ReceivePrefill(null, null, null, null, new[] { ("pk1", "Вода питьевая 0,5 л", "шт", 3.0, (double?)null) }));
            UiShot.Settle(14);
            var rs = typeof(PurchasesWindow).GetField("_receive", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
            var line = ((IEnumerable<ReceivingLineVm>)rs.GetType().GetField("Lines")!.GetValue(rs)!).First();

            window.GetVisualDescendants().OfType<TextBox>().Any(t => Equals(t.Tag, "rcv-cell") && t.IsEffectivelyVisible
                && (Avalonia.Automation.AutomationProperties.GetName(t) ?? "").StartsWith(ReceivingWholesale.Label, StringComparison.Ordinal)).Should().BeFalse($"пока не раскрыто — поля нет ({tag})");
            var add = window.GetVisualDescendants().OfType<TextBlock>().First(t => Equals(t.Tag, "rcv-wholesale-add") && t.IsEffectivelyVisible);
            add.Text.Should().Be(ReceivingWholesale.AddText);

            UiDrive.Click(window, add);
            UiShot.Settle(8);
            var wholesale = window.GetVisualDescendants().OfType<TextBox>().First(t => Equals(t.Tag, "rcv-cell") && t.IsEffectivelyVisible
                && (Avalonia.Automation.AutomationProperties.GetName(t) ?? "").StartsWith(ReceivingWholesale.Label, StringComparison.Ordinal));
            add.IsEffectivelyVisible.Should().BeFalse();
            RectIn(wholesale, window).Right.Should().BeLessThanOrEqualTo(w + 0.5, $"поле в окне ({tag})");
            NoOverlap(window, window, tag);

            UiDrive.Type(window, wholesale, "27,5");
            line.WholesalePrice.Should().Be(27.5);
            Press(window, Key.Tab, PhysicalKey.Tab); // Tab/Enter из «Оптовая цена» — в поле скана
            wholesale.Text.Should().Be("27,50", "уход из поля — нормальный показ с копейками");
            line.WholesalePrice.Should().Be(27.5);
        }
        finally
        {
            CatalogCacheService.Products.Clear();
            foreach (var p in saved)
                CatalogCacheService.Products.Add(p);
            ReceivingWholesale.SessionOn = oldSession;
            window.Close();
            UiShot.Pump();
        }
    }
}
