using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using SkiaSharp;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (отзыв клиента: «приёмку сделал, потом в Склад → Номенклатура долго ищешь тот же товар и исправляешь название»): «✎ Изменить товар» в строке приёмки —
/// «Склад → Приёмка», «Закупки → Приём товара», «Закупка по накладной», «Накладная прихода». Кнопка есть только у товара склада и с правом «Склад: редактирование»;
/// после сохранения строка обновлена, количество и цена накладной не потеряны. Сама карточка подменена (ReceivingCardEditor.EditorOverride).</summary>
[Collection("UiScenarios")]
public sealed class ReceivingEditProductUiTests : IDisposable
{
    private const string Id = "rcv-edit-1";
    private const string Name = "Молоко «Тест» 1 л";
    private const string NewName = "Молоко пастеризованное «Тест» 1 л";
    private readonly List<CatalogProductTileVm> _saved = new();
    private bool _seeded;

    public ReceivingEditProductUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        ReceivingCardEditor.CanEditOverride = null;
        ReceivingCardEditor.EditorOverride = null;
        if (!_seeded)
            return;
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
    }

    private static CatalogProductTileVm Tile(string name, string price, string barcode, double qty = 10) =>
        new(Id, name, price, false) { Barcode = barcode, Unit = "шт", Quantity = qty, PurchasePrice = 50 };

    private async Task Prepare()
    {
        await TestHost.WarmAsync();
        _saved.AddRange(CatalogCacheService.Products);
        _seeded = true;
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.Add(Tile(Name, "100.00 сом", "4600000099011"));
    }

    /// <summary>Снимок для глаз: %TEMP%/nurmarket-tests/ui-actual/rcv-edit-{окно}-{язык}-{ширина}x{высота}.png.</summary>
    private static void SaveShot(Window window, string name)
    {
        using var shot = UiShot.Render(window);
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "rcv-edit-" + name + ".png"), data.ToArray());
    }

    private static List<CatalogProductTileVm> HookEditor()
    {
        var opened = new List<CatalogProductTileVm>();
        ReceivingCardEditor.CanEditOverride = () => true;
        ReceivingCardEditor.EditorOverride = before =>
        {
            opened.Add(before);
            return Task.FromResult<CatalogProductTileVm?>(Tile(NewName, "120.00 сом", "4600000099028"));
        };
        return opened;
    }

    private static ReceivingLineVm ExistingLine() => new()
    {
        ProductId = Id, Barcode = "4600000099011", ProductName = Name, OriginalName = Name, Unit = "шт", OriginalUnit = "шт", Source = ReceivingSource.Warehouse,
        StockBefore = 10, Quantity = 7, PurchasePrice = 55, SalePrice = 100, OriginalPurchasePrice = 50, OriginalSalePrice = 100,
    };

    private static List<Button> EditButtons(Visual root) =>
        root.GetVisualDescendants().OfType<Button>().Where(b => Equals(b.Tag, "rcv-editproduct") && b.IsEffectivelyVisible && b.Bounds.Width > 0).ToList();

    private static Rect RectIn(Visual root, Control c) => new(c.TranslatePoint(default, root)!.Value, c.Bounds.Size);

    private static void NoOverlap(Visual area, Button button, string tag)
    {
        if (TopLevel.GetTopLevel(button) is Window window)
            TextClipChecker.Find(window, "rcv-edit", tag).Where(v => v.Detail.Contains('✎')).Select(v => v.Detail).Should().BeEmpty($"подпись кнопки не обрезана ({tag})");
        foreach (var text in button.GetVisualDescendants().OfType<TextBlock>())
            (text.TranslatePoint(new Point(0, text.Bounds.Height), button)!.Value.Y).Should().BeLessThanOrEqualTo(button.Bounds.Height + 0.5, $"подпись внутри кнопки по высоте ({tag})");
        var box = RectIn(area, button);
        box.Left.Should().BeGreaterThanOrEqualTo(-0.5, tag);
        box.Right.Should().BeLessThanOrEqualTo(area.Bounds.Width + 0.5, $"кнопка не выходит за край ({tag})");
        foreach (var other in area.GetVisualDescendants().OfType<Control>().Where(c => c is TextBox or Button && !ReferenceEquals(c, button)
                     && c.IsEffectivelyVisible && c.Bounds.Width > 0 && !button.GetVisualDescendants().Contains(c) && !button.GetVisualAncestors().Contains(c)))
        {
            var cross = RectIn(area, other).Intersect(box);
            (cross.Width > 1 && cross.Height > 1).Should().BeFalse($"кнопка не налезает на {other.GetType().Name} «{(other as TextBox)?.Text ?? (other as Button)?.Content}» ({tag})");
        }
    }

    /// <summary>Нажать как человек: кнопка прокручена в видимую часть, и в точке нажатия действительно она (иначе на узком окне клик уходил бы мимо).</summary>
    private static void Press(Window window, Button button, string tag)
    {
        button.BringIntoView();
        UiShot.Settle(8);
        var centre = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        var hit = window.GetVisualAt(centre);
        (hit?.GetSelfAndVisualAncestors().Contains(button) == true).Should().BeTrue($"в точке {centre} при окне {window.Bounds.Size} должна лежать сама кнопка, а лежит {hit?.GetType().Name} ({tag})");
        UiDrive.Click(window, button);
    }

    public static IEnumerable<object[]> Sizes() =>
        new (int W, int H)[] { (1024, 600), (1366, 768) }
            .SelectMany(s => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }.Select(l => new object[] { s.W, s.H, l }));

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task WarehouseReceiving_Button_UpdatesLine_KeepsQuantityAndInvoicePrice(int width, int height, AppLanguage lang)
    {
        await Prepare();
        UiShot.Setup(UiTheme.Light, lang);
        var opened = HookEditor();
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        var vm = (WarehouseViewModel)window.DataContext!;
        try
        {
            using var _ = UiShot.Render(window, new UiSize(width, height));
            UiDrive.Find<TabControl>(window, "WarehouseTabs").SelectedItem = UiDrive.Find<TabItem>(window, "ReceivingTabItem");
            UiShot.Settle();
            vm.ReceivingLines.Clear();
            var line = ExistingLine();
            var fresh = new ReceivingLineVm { ProductName = "Новый товар", Source = ReceivingSource.Unknown, Quantity = 1 };
            vm.ReceivingLines.Add(line);
            UiShot.Settle(10);
            var tag = $"{width}x{height} {lang}";
            var card = RcvCards.Card(window, line);
            RcvCards.Expand(card); // 2026-12-11: редкое — в раскрытой части строки (компактный вид приёмки)
            var button = EditButtons(card).Should().ContainSingle($"у товара склада кнопка есть ({tag})").Which;
            Avalonia.Automation.AutomationProperties.GetName(button).Should().StartWith(ReceivingCardEditor.ButtonText, "подсказка и имя для программ чтения — «Изменить товар»");
            button.BringIntoView();
            UiShot.Settle(6);
            SaveShot(window, $"warehouse-{lang}-{width}x{height}");
            NoOverlap(card, button, tag);

            Press(window, button, tag);
            UiRobot.WaitFor(() => line.ProductName == NewName, 6000);
            UiShot.Settle(10);

            opened.Select(t => t.Id).Should().Equal(Id);
            line.Barcode.Should().Be("4600000099028");
            line.SalePrice.Should().Be(120);
            line.Quantity.Should().Be(7, "количество приёмки не потеряно");
            line.PurchasePrice.Should().Be(55, "цена накладной остаётся");
            vm.ReceivingLines.Should().ContainSingle();
            var after = RcvCards.Card(window, line);
            RcvCards.Field(window, line, "name").Text.Should().Be(NewName);
            RcvCards.Field(window, line, "qty").Text.Should().Be("7");
            after.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == "4600000099028").Should().BeTrue($"новый штрихкод в строке ({tag})");

            vm.ReceivingLines.Add(fresh);
            UiShot.Settle(10);
            EditButtons(RcvCards.Card(window, fresh)).Should().BeEmpty($"у новой строки карточки на сервере ещё нет ({tag})");
        }
        finally
        {
            vm.ReceivingLines.Clear();
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task WarehouseReceiving_WithoutEditRight_NoButton()
    {
        await Prepare();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        ReceivingCardEditor.CanEditOverride = () => false;
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        var vm = (WarehouseViewModel)window.DataContext!;
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiDrive.Find<TabControl>(window, "WarehouseTabs").SelectedItem = UiDrive.Find<TabItem>(window, "ReceivingTabItem");
            UiShot.Settle();
            vm.ReceivingLines.Clear();
            var line = ExistingLine();
            vm.ReceivingLines.Add(line);
            UiShot.Settle(10);
            EditButtons(RcvCards.Card(window, line)).Should().BeEmpty();
        }
        finally
        {
            vm.ReceivingLines.Clear();
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task PurchasesReceive_Button_UpdatesRow_KeepsQuantity(int width, int height, AppLanguage lang)
    {
        await Prepare();
        UiShot.Setup(UiTheme.Light, lang);
        var opened = HookEditor();
        var window = new PurchasesWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(width, height));
            window.OpenReceive(new ReceivePrefill(null, null, null, null, new[] { (Id, Name, "шт", 3.0, (double?)55) }));
            UiShot.Settle(12);
            var tag = $"{width}x{height} {lang}";
            var rs = typeof(PurchasesWindow).GetField("_receive", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
            var line = ((IEnumerable<ReceivingLineVm>)rs.GetType().GetField("Lines")!.GetValue(rs)!).Single();
            var button = EditButtons(window).Should().ContainSingle(tag).Which;
            SaveShot(window, $"purchases-{lang}-{width}x{height}");
            NoOverlap(button.GetVisualAncestors().OfType<Border>().First(b => b.MinHeight == 66), button, tag); // строка приёма

            Press(window, button, tag);
            UiRobot.WaitFor(() => line.ProductName == NewName, 6000);
            UiShot.Settle(12);

            opened.Should().ContainSingle();
            line.Quantity.Should().Be(3);
            line.PurchasePrice.Should().Be(55);
            line.SalePrice.Should().Be(120);
            line.Barcode.Should().Be("4600000099028");
            var texts = window.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            texts.Should().Contain(NewName).And.Contain("4600000099028").And.Contain("3").And.Contain("55").And.Contain("120");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task PurchasesReceive_WithoutEditRight_NoButton()
    {
        await Prepare();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        ReceivingCardEditor.CanEditOverride = () => false;
        var window = new PurchasesWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            window.OpenReceive(new ReceivePrefill(null, null, null, null, new[] { (Id, Name, "шт", 3.0, (double?)55) }));
            UiShot.Settle(12);
            EditButtons(window).Should().BeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task InvoiceEditor_Button_UpdatesRow_KeepsQuantityAndPurchase(int width, int height, AppLanguage lang)
    {
        await Prepare();
        UiShot.Setup(UiTheme.Light, lang);
        HookEditor();
        var tile = CatalogCacheService.Products.Single();
        var draft = new InvoiceEditorWindow.PurchaseDraft { Suppliers = [] };
        draft.Rows.Add(new InvoiceEditorWindow.DraftRow
        {
            Line = PurchaseReceivingService.FromTile(tile, 3), Existing = tile, InvoiceName = Name, Barcode = "4600000099011", Unit = "шт", Qty = "3", Purchase = "55", Price = "100",
        });
        draft.Rows.Add(new InvoiceEditorWindow.DraftRow { Line = new ReceivingLineVm { Source = ReceivingSource.Unknown }, InvoiceName = "Новый товар", Qty = "1", Purchase = "1", Price = "2" });
        var window = new InvoiceEditorWindow(draft);
        try
        {
            using var _ = UiShot.Render(window, new UiSize(width, height));
            UiShot.Settle(10);
            var tag = $"{width}x{height} {lang}";
            var button = EditButtons(window).Should().ContainSingle($"только у товара склада ({tag})").Which;
            SaveShot(window, $"editor-{lang}-{width}x{height}");
            NoOverlap((Visual)button.GetVisualAncestors().OfType<Grid>().First(g => g.ColumnDefinitions.Count == 10), button, tag); // таблица накладной

            Press(window, button, tag);
            UiRobot.WaitFor(() => draft.Rows[0].Existing!.Title == NewName, 6000);
            UiShot.Settle(10);

            var row = draft.Rows[0];
            row.InvoiceName.Should().Be(NewName);
            row.Barcode.Should().Be("4600000099028");
            row.Price.Should().Be("120");
            row.Qty.Should().Be("3");
            row.Purchase.Should().Be("55");
            row.Line.OriginalName.Should().Be(NewName);
            EditButtons(window).Should().ContainSingle(tag);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvoiceDocument_Button_OnlyWithRight_UpdatesName(bool canEdit)
    {
        await Prepare();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var opened = HookEditor();
        ReceivingCardEditor.CanEditOverride = () => canEdit;
        var receipt = new SupplierReceipt("rc-edit", "s1", "Поставщик", "кассир", new DateTime(2026, 11, 27, 10, 0, 0), 1, 385, 0,
            new[] { new SupplierReceiptLine("l1", Id, Name, "", 7, 55, 0, "шт", Barcode: "4600000099011") });
        var window = new InvoiceDocumentWindow(receipt, null, false, null, null);
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1296, 879)); // обычный экран: на 1024×600 в Headless окно считает экран большим и таблицу закрывают плитки
            UiShot.Settle(12);
            if (!canEdit)
            {
                EditButtons(window).Should().BeEmpty();
                return;
            }
            SaveShot(window, "document-1296x879");
            var button = EditButtons(window).Should().ContainSingle().Which;
            NoOverlap(button.GetVisualAncestors().OfType<ListBoxItem>().First(), button, "накладная 1296x879");
            Press(window, button, "накладная 1296x879");
            UiRobot.WaitFor(() => UiDrive.AllText(window).Contains(NewName), 6000);
            opened.Should().ContainSingle($"нажатие открыло карточку");
            UiDrive.AllText(window).Should().Contain(NewName).And.Contain("4600000099028");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
