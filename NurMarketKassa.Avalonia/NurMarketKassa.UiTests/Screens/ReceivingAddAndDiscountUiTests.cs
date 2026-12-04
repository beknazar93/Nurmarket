using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (видео клиента Umag): «Закупки → Приём товара» — кнопки «Из списка» и «+ Новый товар» под таблицей, сумма строки вписывается,
/// «+ Скидка» (процент или цена со скидкой) и «Бонус»; на 1024×600 всё в окне и поля не налезают.</summary>
[Collection("UiScenarios")]
public sealed class ReceivingAddAndDiscountUiTests
{
    public ReceivingAddAndDiscountUiTests() => TestHost.Ensure();

    private static Rect RectIn(Visual v, Visual root) => new(v.TranslatePoint(default, root) ?? default, v.Bounds.Size);

    private static void NoOverlap(Window window, string tag)
    {
        var boxes = window.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 1 && c.Bounds.Height > 1
            && (c is TextBox { Tag: string } || c is TextBlock { Tag: "rcv-discount-add" or "rcv-bonus-toggle" or "rcv-discount-note" or "rcv-wholesale-add" })).ToList();
        for (var i = 0; i < boxes.Count; i++)
        {
            RectIn(boxes[i], window).Right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 0.5, $"в окне ({tag}): {boxes[i].Tag}");
            for (var j = i + 1; j < boxes.Count; j++)
            {
                var inter = RectIn(boxes[i], window).Intersect(RectIn(boxes[j], window));
                (inter.Width > 1.5 && inter.Height > 1.5).Should().BeFalse($"не налезают ({tag}): {boxes[i].Tag}/{boxes[j].Tag}");
            }
        }
    }

    private static void Shot(Window window, string name)
    {
        using var shot = UiShot.Render(window);
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, name + ".png"), data.ToArray());
    }

    [AvaloniaTheory]
    [InlineData(1024, 600, AppLanguage.Russian)]
    [InlineData(1024, 600, AppLanguage.Kyrgyz)]
    [InlineData(1366, 768, AppLanguage.Uzbek)]
    public async Task Receive_SumDiscountBonusAndNewProduct(int w, int h, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var saved = CatalogCacheService.Products.ToList();
        CatalogCacheService.Products.Clear();
        const string title = "Вода питьевая негазированная 0,5 л";
        CatalogCacheService.Products.Add(new CatalogProductTileVm("ad1", title, "30 сом", false) { Barcode = "4600000000011", Unit = "шт", Quantity = 10, PurchasePrice = 100 });
        var window = new PurchasesWindow();
        var tag = $"{w}x{h} {lang}";
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            window.OpenReceive(new ReceivePrefill(null, null, null, null, new[] { ("ad1", title, "шт", 4.0, (double?)100) }));
            UiShot.Settle(12);
            var rs = typeof(PurchasesWindow).GetField("_receive", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
            var lines = (IList<ReceivingLineVm>)rs.GetType().GetField("Lines")!.GetValue(rs)!;
            var line = lines.Single();

            Button Named(string name) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name && b.IsEffectivelyVisible);
            TextBox Box(string watermarkOrNull, int index = 0) => window.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible && t.Watermark == watermarkOrNull).ElementAt(index);
            TextBlock Link(string t) => window.GetVisualDescendants().OfType<TextBlock>().First(x => x.IsEffectivelyVisible && Equals(x.Tag, t));
            string Name(Control c) => Avalonia.Automation.AutomationProperties.GetName(c) ?? "";
            var sumCaption = Tr.T("Сумма закупки", "Сатып алуу суммасы", "Purchase total", "Alış tutarı", "Xarid summasi");
            TextBox Sum() => window.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && Name(t).StartsWith(sumCaption, StringComparison.Ordinal));

            foreach (var name in new[] { "ReceiveFromListButton", "ReceiveNewProductButton" })
            {
                var r = RectIn(Named(name), window);
                r.Bottom.Should().BeLessThanOrEqualTo(window.Bounds.Height + 0.5, $"{name} в окне ({tag})");
                r.Right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 0.5, $"{name} в окне ({tag})");
            }
            window.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "ReceiveInvoiceImportButton").Should().BeFalse("в кассе накладную из файла не загружают (решение 21.11)");

            // сумма строки из накладной → цена за единицу
            Sum().Text.Should().Be("400");
            UiDrive.Type(window, Sum(), "360");
            UiShot.Settle(4);
            line.PurchasePrice.Should().Be(90, tag);
            line.LineTotal.Should().Be(360);

            // скидка процентом
            Link("rcv-discount-add").BringIntoView();
            UiShot.Settle(4);
            UiDrive.Click(window, Link("rcv-discount-add"));
            UiShot.Settle(8);
            var percent = window.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && Name(t).StartsWith(Tr.T("Скидка %", "Арзандатуу %", "Discount %", "İndirim %", "Chegirma %"), StringComparison.Ordinal));
            UiDrive.Type(window, percent, "10");
            UiShot.Settle(4);
            UiDrive.Click(window, Sum()); // уход из поля — правка дописана
            UiShot.Settle(6);
            line.PurchasePrice.Should().Be(81, tag);
            line.ListPrice.Should().Be(90);
            Link("rcv-discount-note").Text.Should().Be(line.DiscountNoteText);

            // цена со скидкой
            var price = window.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && Name(t).StartsWith(Tr.T("Цена со скидкой", "Арзандатылган баа", "Discounted price", "İndirimli fiyat", "Chegirmali narx"), StringComparison.Ordinal));
            price.Text.Should().Be("81");
            UiDrive.Type(window, price, "45");
            UiDrive.Click(window, Sum());
            UiShot.Settle(6);
            line.PurchasePrice.Should().Be(45, tag);
            line.DiscountPercent.Should().Be(50);
            NoOverlap(window, tag + " скидка");
            Shot(window, $"rcv-add-discount-{lang}-{w}x{h}");

            // бонус и обратно
            Link("rcv-bonus-toggle").BringIntoView();
            UiShot.Settle(4);
            UiDrive.Click(window, Link("rcv-bonus-toggle"));
            UiShot.Settle(8);
            line.IsBonus.Should().BeTrue(tag);
            line.PurchasePrice.Should().Be(0);
            NoOverlap(window, tag + " бонус");
            Shot(window, $"rcv-add-bonus-{lang}-{w}x{h}");
            Link("rcv-bonus-toggle").BringIntoView();
            UiShot.Settle(4);
            UiDrive.Click(window, Link("rcv-bonus-toggle"));
            UiShot.Settle(8);
            line.IsBonus.Should().BeFalse();
            line.PurchasePrice.Should().Be(90);

            // «+ Новый товар»: новая строка, курсор в названии
            UiDrive.Click(window, Named("ReceiveNewProductButton"));
            UiShot.Settle(12);
            lines.Count.Should().Be(2, tag);
            lines[0].IsNew.Should().BeTrue();
            var focused = TopLevel.GetTopLevel(window)!.FocusManager!.GetFocusedElement() as TextBox;
            focused.Should().NotBeNull(tag);
            focused!.Watermark.Should().Be(Tr.T("Название нового товара", "Жаңы товардын аты", "New product name", "Yeni ürün adı", "Yangi mahsulot nomi"));
            NoOverlap(window, tag + " новый");
            Shot(window, $"rcv-add-new-{lang}-{w}x{h}");

            var clips = TextClipChecker.Find(window, "purchases-receive-add", tag).Where(v => v.Detail.Contains("Receive") && v.Detail.Contains("Button")).Select(v => v.Detail).ToList();
            clips.Should().BeEmpty(tag);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            CatalogCacheService.Products.Clear();
            CatalogCacheService.Products.AddRange(saved);
        }
    }

    /// <summary>Программа владельца: «Загрузить накладную» в «Приёме товара» — строки файла со скидкой попадают в этот приём с ценой со скидкой.</summary>
    [AvaloniaFact]
    public async Task OwnerReceive_LoadInvoice_PutsLinesIntoThisReceipt()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Kyrgyz);
        UiFake.Reset();
        UiFake.Server.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест\",\"role\":\"owner\",\"can_view_settings\":true}}");
        UiFake.Server.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест\",\"role\":\"owner\",\"can_view_settings\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        var isOwner = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
        var wasOwner = AppMode.IsOwner;
        isOwner.SetValue(null, true);
        var csv = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "rcv-invoice-" + Guid.NewGuid().ToString("N")[..8] + ".csv");
        Directory.CreateDirectory(Path.GetDirectoryName(csv)!);
        File.WriteAllLines(csv, new[] { "Наименование;Кол-во;Цена;Скидка %;Сумма", "Рис тестовый приёмки;10;100;10;900", "Соль тестовая приёмки;2;30;;60" }, System.Text.Encoding.UTF8);
        var window = new PurchasesWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1024, 600));
            window.OpenReceive(null);
            UiShot.Settle(12);
            var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ReceiveInvoiceImportButton" && b.IsEffectivelyVisible);
            RectIn(button, window).Right.Should().BeLessThanOrEqualTo(1024.5);
            RectIn(button, window).Bottom.Should().BeLessThanOrEqualTo(600.5);
            Shot(window, "rcv-add-owner-Kyrgyz-1024x600");

            const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            var state = typeof(PurchasesWindow).GetField("_receive", hidden)!.GetValue(window)!;
            var target = (IInvoiceImportTarget)Activator.CreateInstance(typeof(PurchasesWindow).GetNestedType("ReceiveInvoiceTarget", hidden)!, hidden, null, new[] { window, state }, null)!;
            var run = InvoiceImportFlow.RunAsync(window, target, csv);
            InvoiceImportWindow? preview = null;
            for (var i = 0; i < 100 && preview is null; i++)
            {
                UiShot.Settle(2, 30);
                await Task.Delay(30);
                preview = window.OwnedWindows.OfType<InvoiceImportWindow>().FirstOrDefault();
            }
            preview.Should().NotBeNull("открылось окно предпросмотра накладной");
            UiShot.Settle(8);
            var add = preview!.GetVisualDescendants().OfType<Button>().First(b => (Avalonia.Automation.AutomationProperties.GetName(b) ?? "").StartsWith("Кабыл алууга кошуу", StringComparison.Ordinal));
            add.IsEnabled.Should().BeTrue();
            UiDrive.Click(preview, add);
            for (var i = 0; i < 100 && !run.IsCompleted; i++)
            {
                UiShot.Settle(2, 30);
                await Task.Delay(30);
            }
            run.IsCompleted.Should().BeTrue();
            UiShot.Settle(8);

            var lines = (IList<ReceivingLineVm>)state.GetType().GetField("Lines")!.GetValue(state)!;
            lines.Select(l => (l.ProductName, l.Quantity, l.PurchasePrice)).Should().BeEquivalentTo(new[] { ("Рис тестовый приёмки", 10.0, 90.0), ("Соль тестовая приёмки", 2.0, 30.0) });
            lines.Should().OnlyContain(l => l.PurchaseIsManual, "цену из накладной поставщик не подменяет");
            var invoices = (System.Collections.ICollection)state.GetType().GetField("Invoices")!.GetValue(state)!;
            invoices.Count.Should().Be(1, "перед «Оприходовать» накладная сверяется с уже проведёнными");
            lines.Clear();
            invoices.Count.Should().Be(0, "список очистили без проведения");
        }
        finally
        {
            foreach (var owned in window.OwnedWindows.ToList())
                owned.Close();
            window.Close();
            UiShot.Pump();
            isOwner.SetValue(null, wasOwner);
            UiFake.Reset();
            try { File.Delete(csv); } catch { /* временный файл */ }
        }
    }
}
