using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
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

/// <summary>2026-12-04 (видео клиента Umag, В7–В13): «Сверка сканером», комментарий, отложенные приёмы, выбор нескольких товаров поставщика, «✎» у поставщика,
/// «Итоги по дням» в реестре, наценка в карточке товара. Размеры 1920×1080, 1366×768, 1024×768 и сенсорная тема. Папки — временные.</summary>
[Collection("UiScenarios")]
public sealed class Receiving1204UiTests : IDisposable
{
    private const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-r1204-ui-" + Guid.NewGuid().ToString("N"));
    private readonly List<CatalogProductTileVm> _saved;

    public Receiving1204UiTests()
    {
        TestHost.Ensure();
        Directory.CreateDirectory(_dir);
        ReceivingDraftStore.DataDirOverride = _dir;
        ReceivingDraftStore.Disabled = false;
        ReceivingDraftStore.ResetForTests();
        ReceivingViewPrefs.FileOverride = Path.Combine(_dir, "receiving-view.json");
        ReceivingViewPrefs.ResetForTests();
        ReceivingDraftUi.ShowModal = (dialog, owner) => dialog.ShowDialog<bool?>(owner!);
        _saved = CatalogCacheService.Products.ToList();
    }

    /// <summary>Свой каталог — после входа: вход подтягивает товары заглушки сервера и затирал бы его.</summary>
    private static void SetCatalog()
    {
        UiShot.Settle(10, 30);
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.Add(Tile("rc1204-1", "Вода питьевая негазированная 0,5 л", "4600000000011"));
        CatalogCacheService.Products.Add(Tile("rc1204-2", "Сок яблочный осветлённый 1 л", "4600000000028"));
        CatalogCacheService.Products.Add(Tile("rc1204-3", "Печенье овсяное", "4600000000035"));
    }

    public void Dispose()
    {
        ReceivingDraftUi.ShowModal = (dialog, owner) => PosDialogHost.ShowModalAsync(dialog, owner);
        ReceivingDraftStore.Disabled = true;
        ReceivingDraftStore.DataDirOverride = null;
        ReceivingDraftStore.ResetForTests();
        ReceivingViewPrefs.FileOverride = null;
        ReceivingViewPrefs.ReloadForTests();
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
        try { Directory.Delete(_dir, true); } catch (IOException) { /* антивирус */ }
    }

    private static CatalogProductTileVm Tile(string id, string title, string barcode) =>
        new(id, title, "130 сом", false) { Barcode = barcode, Unit = "шт", Quantity = 10, PurchasePrice = 100 };

    private static async Task LoginOwnerAsync()
    {
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
    }

    private static void StubOwner()
    {
        UiFake.Reset();
        var fake = UiFake.Server;
        fake.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест\",\"role\":\"owner\",\"can_view_settings\":true}}");
        fake.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест\",\"role\":\"owner\",\"can_view_settings\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        fake.Json("GET", "/api/main/clients/", 200, "{\"count\":1,\"results\":[{\"id\":\"sa\",\"full_name\":\"Альфа Дистрибуция\",\"phone\":\"+996700000001\",\"type\":\"suppliers\"}]}");
        fake.Json("GET", "/api/main/suppliers/receipts/", 200, "{\"results\":[]}");
        fake.Json("GET", "/api/main/suppliers/sa/products/", 200, "[" +
            "{\"id\":\"rc1204-1\",\"name\":\"Вода питьевая негазированная 0,5 л\",\"unit\":\"шт\",\"purchase_price\":100,\"quantity\":10}," +
            "{\"id\":\"rc1204-2\",\"name\":\"Сок яблочный осветлённый 1 л\",\"unit\":\"шт\",\"purchase_price\":100,\"quantity\":10}," +
            "{\"id\":\"rc1204-3\",\"name\":\"Печенье овсяное\",\"unit\":\"шт\",\"purchase_price\":100,\"quantity\":10}]");
    }

    private static bool WaitFor(Func<bool> condition, int ms = 8000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < until)
            UiShot.Settle(1, 30);
        return condition();
    }

    private static object State(PurchasesWindow w) => typeof(PurchasesWindow).GetField("_receive", Hidden)!.GetValue(w)!;

    private static T Field<T>(object state, string name) => (T)state.GetType().GetField(name)!.GetValue(state)!;

    private static IList<ReceivingLineVm> Lines(PurchasesWindow w) => Field<IList<ReceivingLineVm>>(State(w), "Lines");

    private static Button Named(Visual root, string name) => root.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name && b.IsEffectivelyVisible);

    private static void Press(Window w, Button b)
    {
        b.BringIntoView();
        UiShot.Settle(3);
        UiDrive.Click(w, b);
        UiShot.Settle(8, 20);
    }

    private static void Scan(PurchasesWindow w, string code)
    {
        var box = Field<TextBox>(State(w), "Scan");
        box.IsEnabled.Should().BeTrue();
        UiDrive.Type(w, box, code);
        box.Text.Should().Be(code, "штрихкод набран в поле скана");
        w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        WaitFor(() => string.IsNullOrEmpty(box.Text), 3000).Should().BeTrue($"скан {code} принят");
        UiShot.Settle(6, 20);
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

    /// <summary>Налезание и обрезание — только у новых элементов приёма (остальное окно проверяют свои тесты).</summary>
    private static List<string> Problems(Window window, string tag)
    {
        // подсказку при наведении (после нажатия мышь стоит над элементом) за налезание не считаем
        window.MouseMove(new Point(2, 2));
        foreach (var c in window.GetVisualDescendants().OfType<Control>().ToList())
            ToolTip.SetIsOpen(c, false);
        UiShot.Settle(4);
        var found = new List<string>();
        found.AddRange(FormFieldsOverlapUiTests.FindViolations(window, "purchases-receive-1204").Select(v => v.Key + " — " + v.Detail));
        found.AddRange(OverlapProbe.Find(window));
        if (found.Any(f => f.StartsWith("ListBoxItem", StringComparison.Ordinal)))
            found.AddRange(window.GetVisualDescendants().OfType<ListBoxItem>().Select(i => $"item vis={i.IsEffectivelyVisible} {i.Bounds} y={i.TranslatePoint(default, window)} data={i.DataContext} parent={i.Parent?.GetType().Name}"));
        found.AddRange(TextClipChecker.Find(window, "purchases-receive-1204", tag).Select(v => v.Detail));
        var mine = window.GetVisualDescendants().OfType<Control>()
            .Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 1 && (c.Name is "ReceiveVerifyBar" or "ReceiveVerifyButton" or "ReceiveVerifyAccept" or "ReceiveVerifyReset" or "ReceiveVerifyDone"
                or "ReceiveHeldButton" or "ReceiveCommentBox" or "SupplierEditButton" or "ReceiveGoodsCheckAll" or "ReceiveGoodsAddChecked"))
            .ToList();
        foreach (var c in mine)
        {
            var r = new Rect(c.TranslatePoint(default, window) ?? default, c.Bounds.Size);
            // кнопки ряда под таблицей могут уезжать в прокрутку по высоте, но не вправо за окно
            if (r.Right > window.Bounds.Width + 0.5)
                found.Add($"{c.Name} выходит за правый край окна: {r}");
        }
        return found;
    }

    [AvaloniaTheory]
    [InlineData(1920, 1080, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1366, 768, UiTheme.Touch, AppLanguage.Uzbek)]
    [InlineData(1024, 768, UiTheme.Touch, AppLanguage.Kyrgyz)]
    [InlineData(1024, 768, UiTheme.Light, AppLanguage.Russian)]
    public async Task Verify_Comment_And_HeldDrafts(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        StubOwner();
        await LoginOwnerAsync();
        SetCatalog();
        var window = new PurchasesWindow();
        var tag = $"{w}x{h}-{theme}-{lang}";
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            window.OpenReceive(new ReceivePrefill(null, null, null, null, new[]
            {
                ("rc1204-1", "Вода питьевая негазированная 0,5 л", "шт", 4.0, (double?)100), ("rc1204-2", "Сок яблочный осветлённый 1 л", "шт", 2.0, (double?)100),
            }));
            UiShot.Settle(14, 20);
            var water = Lines(window).Single(l => l.ProductId == "rc1204-1");
            var juice = Lines(window).Single(l => l.ProductId == "rc1204-2");

            var comment = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "ReceiveCommentBox");
            comment.BringIntoView();
            UiShot.Settle(3);
            UiDrive.Type(window, comment, "две коробки мятые");

            // ---------- сверка сканером
            Press(window, Named(window, "ReceiveVerifyButton"));
            Field<bool>(State(window), "Verify").Should().BeTrue(tag);
            Scan(window, "4600000000011");
            water.ScannedQty.Should().Be(1, tag);
            water.Quantity.Should().Be(4, "скан при сверке не меняет количество");
            Scan(window, "4600000000035"); // товара нет в накладной
            WaitFor(() => Lines(window).Count == 3).Should().BeTrue(tag);
            var cookie = Lines(window).Single(l => l.ProductId == "rc1204-3");
            cookie.Quantity.Should().Be(0);
            cookie.ScannedQty.Should().Be(1);

            TextBlock Note(ReceivingLineVm line) => window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible && Equals(t.Tag, "rcv-verify-note")
                && (Avalonia.Automation.AutomationProperties.GetName(t) ?? "").EndsWith(line.ProductName, StringComparison.Ordinal));
            Note(water).Text.Should().Be(ReceivingScanVerify.RowText(water));
            Note(juice).BringIntoView();
            UiShot.Settle(6, 20);
            Shot(window, "r1204-verify-before-note-" + tag);
            UiDrive.Click(window, Note(juice)); // без сканера — нажатием
            UiShot.Settle(6);
            juice.ScannedQty.Should().Be(2, tag);
            Note(juice).Text.Should().StartWith("✓");
            Shot(window, "r1204-verify-" + tag);
            Problems(window, tag).Should().BeEmpty(tag + " сверка");

            Press(window, Named(window, "ReceiveVerifyAccept"));
            WaitFor(() => window.OwnedWindows.Any(o => o.IsVisible)).Should().BeTrue("«Принять по скану» спрашивает");
            var ask = window.OwnedWindows.First(o => o.IsVisible);
            water.Quantity.Should().Be(4, "до ответа ничего не меняется");
            UiShot.Settle(6);
            UiDrive.Click(ask, UiDrive.ButtonByText(ask, Tr.T("Принять по скану", "Скан боюнча кабыл алуу", "Accept as scanned", "Okutulana göre al", "Skan bo'yicha qabul qilish")));
            WaitFor(() => Math.Abs(water.Quantity - 1) < 0.001).Should().BeTrue(tag);
            cookie.Quantity.Should().Be(1);
            juice.Quantity.Should().Be(2);
            UiShot.Settle(8);
            Press(window, Named(window, "ReceiveVerifyDone"));
            Field<bool>(State(window), "Verify").Should().BeFalse();
            window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "ReceiveVerifyBar").IsVisible.Should().BeFalse();

            // ---------- отложенные приёмы
            Control Flyout()
            {
                var button = Named(window, "ReceiveHeldButton");
                Press(window, button);
                var content = (Control)((Avalonia.Controls.Flyout)button.Flyout!).Content!;
                WaitFor(() => content.GetVisualDescendants().OfType<Button>().Any()).Should().BeTrue("список «Черновики» открылся");
                return content;
            }
            var list = Flyout();
            Shot(window, "r1204-held-empty-" + tag);
            var hold = list.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ReceiveHoldButton");
            Click(hold);
            WaitFor(() => Lines(window).Count == 0).Should().BeTrue("приём отложен — страница чистая");
            ReceivingHeldDrafts.List(ReceivingDraftSlots.Purchases).Should().ContainSingle();
            ReceivingDraftStore.Load(ReceivingDraftSlots.Purchases).Should().BeNull();
            var heldButton = Named(window, "ReceiveHeldButton");
            (heldButton.Content as string).Should().Contain("(1)");
            Problems(window, tag).Should().BeEmpty(tag + " отложен");

            list = Flyout();
            var row = list.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "rcv-held-open"));
            string.Join(" ", list.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)).Should().Contain("две коробки мятые");
            var panel = (Control)list;
            panel.Bounds.Width.Should().BeLessThanOrEqualTo(w, "список влезает по ширине");
            Click(row);
            WaitFor(() => Lines(window).Count == 3).Should().BeTrue("отложенный приём открыт");
            Lines(window).Single(l => l.ProductId == "rc1204-1").Quantity.Should().Be(1);
            window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "ReceiveCommentBox").Text.Should().Be("две коробки мятые");
            ReceivingHeldDrafts.List(ReceivingDraftSlots.Purchases).Should().BeEmpty();
            ReceivingDraftStore.Load(ReceivingDraftSlots.Purchases)!.Lines.Should().HaveCount(3, "открытый приём снова в своём черновике");
            Shot(window, "r1204-held-opened-" + tag);
            Problems(window, tag).Should().BeEmpty(tag + " открыт");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-04 (живая проверка): после проведения прихода строки сверки «нет в накладной» (количество 0) на странице не остаются.</summary>
    [AvaloniaFact]
    public async Task Verify_ExtraLine_LeavesPage_AfterPosting()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        StubOwner();
        await LoginOwnerAsync();
        SetCatalog();
        BackgroundReceivingQueue.DataDirOverride = Path.Combine(_dir, "queue");
        var window = new PurchasesWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            window.OpenReceive(new ReceivePrefill(null, null, null, null, new[] { ("rc1204-1", "Вода питьевая негазированная 0,5 л", "шт", 4.0, (double?)100) }));
            UiShot.Settle(14, 20);
            Press(window, Named(window, "ReceiveVerifyButton"));
            Scan(window, "4600000000011");
            Scan(window, "4600000000035"); // товара нет в накладной
            WaitFor(() => Lines(window).Count == 2).Should().BeTrue();

            Press(window, Field<Button>(State(window), "Post"));
            var seen = new List<string>();
            bool Extra() => Lines(window).Any(l => l.ProductId == "rc1204-3");
            var until = DateTime.UtcNow.AddSeconds(15);
            while (Extra() && DateTime.UtcNow < until)
            {
                var dialog = window.OwnedWindows.FirstOrDefault(o => o.IsVisible);
                if (dialog is not null)
                {
                    seen.Add(dialog.GetType().Name + " «" + dialog.Title + "»");
                    UiShot.Settle(6);
                    var texts = new[] { "Оприходовать без поставщика", "Оприходовать" };
                    var button = dialog.GetVisualDescendants().OfType<Button>().Where(x => x.IsEffectivelyVisible && x.IsEffectivelyEnabled)
                        .FirstOrDefault(x => x.Content is string c && texts.Contains(c))
                        ?? dialog.GetVisualDescendants().OfType<Button>().Last(x => x.IsEffectivelyVisible && x.Classes.Contains("modal-primary"));
                    Click(button);
                }
                UiShot.Settle(4, 30);
            }
            // проведённую строку очередь может вернуть (стенд сервера приход не принимает) — проверяем строку сверки
            Extra().Should().BeFalse("строка «нет в накладной» ушла вместе с проведённым приходом; окна: " + string.Join("; ", seen));
            Lines(window).Should().NotContain(l => l.Quantity <= 0, "строк с 0 не осталось");
            Field<bool>(State(window), "Verify").Should().BeFalse();
        }
        finally
        {
            foreach (var o in window.OwnedWindows.ToList())
                o.Close();
            window.Close();
            UiShot.Pump();
            BackgroundReceivingQueue.Instance.Shutdown();
            BackgroundReceivingQueue.DataDirOverride = null;
        }
    }

    /// <summary>2026-12-04 (живая проверка): у поставщика без телефона «Сохранить» неактивна — причина написана под полем телефона.</summary>
    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.Uzbek)]
    public async Task SupplierWithoutPhone_ExplainsWhySaveIsDisabled(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        ModalShell.WorkingAreaForTests = new Size(1024, 728);
        var dialog = new SupplierEditDialog(null!, new SupplierInfo("sa", "Альфа Дистрибуция", "", "", "", "", "", "", "", "", null), Array.Empty<SupplierInfo>());
        try
        {
            using var _ = UiShot.Render(dialog);
            UiShot.Settle(8, 20);
            var hint = dialog.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "SupplierPhoneNeeded");
            var save = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("modal-primary"));
            hint.IsEffectivelyVisible.Should().BeTrue();
            hint.Text.Should().NotBeNullOrWhiteSpace();
            save.IsEffectivelyEnabled.Should().BeFalse();
            Shot(dialog, "r1204-supplier-no-phone-" + lang);
            var found = FormFieldsOverlapUiTests.FindViolations(dialog, "supplier-edit-1204").Select(v => v.Key + " — " + v.Detail)
                .Concat(OverlapProbe.Find(dialog)).Concat(TextClipChecker.Find(dialog, "supplier-edit-1204", lang.ToString()).Select(v => v.Detail)).ToList();
            found.Should().BeEmpty();

            var phone = (TextBox)((StackPanel)hint.Parent!).Children.OfType<TextBox>().Single();
            phone.Text = "+996700000001";
            UiShot.Settle(4, 20);
            hint.IsVisible.Should().BeFalse();
            save.IsEffectivelyEnabled.Should().BeTrue();
        }
        finally
        {
            ModalShell.WorkingAreaForTests = null;
            dialog.Close();
            UiShot.Pump();
        }
    }

    /// <summary>Нажатие кнопки внутри выпадающего списка (он живёт в своём слое, мышь окна до него не доходит).</summary>
    private static void Click(Button b)
    {
        b.IsEffectivelyEnabled.Should().BeTrue();
        b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(12, 20);
    }

    [AvaloniaTheory]
    [InlineData(1920, 1080, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1366, 768, UiTheme.Touch, AppLanguage.Kyrgyz)]
    [InlineData(1024, 768, UiTheme.Touch, AppLanguage.Uzbek)]
    public async Task SupplierGoods_SeveralAtOnce_And_EditSupplier(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        StubOwner();
        await LoginOwnerAsync();
        SetCatalog();
        var window = new PurchasesWindow();
        var tag = $"{w}x{h}-{theme}-{lang}";
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            window.OpenReceive(new ReceivePrefill("sa", "Альфа Дистрибуция", null, null, Array.Empty<(string, string, string, double, double?)>()));
            var open = () => Field<Button>(State(window), "SupplierGoods");
            WaitFor(() => (open().Content as string ?? "").Contains("(3)")).Should().BeTrue("товары поставщика загружены: " + open().Content);
            Press(window, open());

            List<CheckBox> Checks() => window.GetVisualDescendants().OfType<CheckBox>().Where(c => c.IsEffectivelyVisible && Equals(c.Tag, "rcv-goods-check")).ToList();
            WaitFor(() => Checks().Count >= 2).Should().BeTrue(tag);
            window.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "ReceiveGoodsAddChecked" && b.IsEffectivelyVisible).Should().BeFalse("пока ничего не отмечено — кнопки нет");
            UiDrive.Click(window, Checks()[0]);
            UiShot.Settle(6);
            UiDrive.Click(window, Checks()[1]);
            UiShot.Settle(6);
            Lines(window).Should().BeEmpty("флажок только отмечает, строку не добавляет");
            (Named(window, "ReceiveGoodsAddChecked").Content as string).Should().Contain("(2)");
            Shot(window, "r1204-goods-" + tag);
            Problems(window, tag).Should().BeEmpty(tag + " товары поставщика");
            Press(window, Named(window, "ReceiveGoodsAddChecked"));
            WaitFor(() => Lines(window).Count == 2).Should().BeTrue(tag);
            Lines(window).Should().OnlyContain(l => l.Quantity == 1);

            if (!Field<bool>(State(window), "GoodsOpen"))
                Press(window, open());
            Press(window, Named(window, "ReceiveGoodsCheckAll"));
            (Named(window, "ReceiveGoodsAddChecked").Content as string).Should().Contain("(3)");
            Press(window, Named(window, "ReceiveGoodsAddChecked"));
            WaitFor(() => Lines(window).Count == 3).Should().BeTrue(tag);
            Lines(window).Select(l => l.Quantity).Should().BeEquivalentTo(new[] { 2.0, 2.0, 1.0 }, "уже лежащие в приёме получают +1");

            // ---------- «✎» у поставщика
            var edit = Named(window, "SupplierEditButton");
            Press(window, edit);
            WaitFor(() => window.OwnedWindows.Any(o => o.IsVisible)).Should().BeTrue("открылось окно поставщика");
            var dialog = window.OwnedWindows.First(o => o.IsVisible);
            dialog.Should().BeOfType<SupplierEditDialog>();
            UiDrive.AllText(dialog).Should().Contain("Альфа Дистрибуция");
            dialog.Close();
            UiShot.Settle(8);
            Lines(window).Count.Should().Be(3, "закрыли без сохранения — приём не изменился");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(1920, 1080, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1366, 768, UiTheme.Touch, AppLanguage.Uzbek)]
    [InlineData(1024, 768, UiTheme.Touch, AppLanguage.Kyrgyz)]
    public async Task Registry_DailyTotals_OffByDefault_AndRemembered(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        StubOwner();
        await LoginOwnerAsync();
        SetCatalog();
        var window = new PurchasesWindow();
        var tag = $"{w}x{h}-{theme}-{lang}";
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiShot.Settle(8);
            typeof(PurchasesWindow).GetField("_tab", Hidden)!.SetValue(window, "registry");
            typeof(PurchasesWindow).GetMethod("ShowRegistry", Hidden)!.Invoke(window, null);
            UiShot.Settle(20, 30);
            var view = (Control)typeof(PurchasesWindow).GetField("_registry", Hidden)!.GetValue(window)!;
            var today = DateTime.Today;
            var receipts = new[]
            {
                new SupplierReceipt("r1", "sa", "Альфа Дистрибуция", "кассир", today.AddHours(10), 0, 1250, 0, Array.Empty<SupplierReceiptLine>()),
                new SupplierReceipt("r2", "sa", "Альфа Дистрибуция", "кассир", today.AddHours(9), 0, 750, 100, Array.Empty<SupplierReceiptLine>()),
                new SupplierReceipt("r3", "sa", "Альфа Дистрибуция", "кассир", today.AddDays(-1).AddHours(12), 0, 300, 0, Array.Empty<SupplierReceiptLine>()),
            };
            view.GetType().GetMethod("ShowReceipts")!.Invoke(view, new object?[] { receipts, false, null });
            UiShot.Settle(12);
            List<Border> Days() => view.GetVisualDescendants().OfType<Border>().Where(b => b.Name == "RegistryDayRow" && b.IsEffectivelyVisible).ToList();
            Days().Should().BeEmpty("по умолчанию список прежний");

            Button Toggle() => view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RegistryDayTotals");
            Press(window, Toggle());
            WaitFor(() => Days().Count == 2).Should().BeTrue("по строке на день");
            var text = string.Join("\n", Days().Select(d => ((TextBlock)d.Child!).Text));
            new string(text.Split('\n')[0].Where(char.IsDigit).ToArray()).Should().Contain("200000", "сумма сегодняшних приходов 2 000,00");
            Shot(window, "r1204-days-" + tag);
            Problems(window, tag).Where(p => p.Contains("Итого") || p.Contains("RegistryDay")).Should().BeEmpty(tag);
            foreach (var day in Days())
            {
                var block = (TextBlock)day.Child!;
                block.TextLayout.Width.Should().BeLessThanOrEqualTo(day.Bounds.Width + 0.5, tag + " строка дня не обрезана");
            }
            ReceivingViewPrefs.ReloadForTests();
            ReceivingViewPrefs.DayTotals.Should().BeTrue("выбор запоминается");

            Press(window, Toggle());
            WaitFor(() => Days().Count == 0).Should().BeTrue();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-25 (сравнение с UMAG, п. 1): «Колонки ▾» реестра приходов — снятая галочка прячет колонку и запоминается; «Показать все» возвращает.</summary>
    [AvaloniaTheory]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1024, 768, UiTheme.Touch, AppLanguage.Kyrgyz)]
    public async Task Registry_Columns_HideAndRemembered(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        StubOwner();
        await LoginOwnerAsync();
        SetCatalog();
        OwnerColumnPrefs.ResetForTests();
        var window = new PurchasesWindow();
        var tag = $"{w}x{h}-{theme}-{lang}";
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiShot.Settle(8);
            typeof(PurchasesWindow).GetField("_tab", Hidden)!.SetValue(window, "registry");
            typeof(PurchasesWindow).GetMethod("ShowRegistry", Hidden)!.Invoke(window, null);
            UiShot.Settle(20, 30);
            var view = (Control)typeof(PurchasesWindow).GetField("_registry", Hidden)!.GetValue(window)!;
            var today = DateTime.Today;
            view.GetType().GetMethod("ShowReceipts")!.Invoke(view, new object?[]
            {
                new[] { new SupplierReceipt("r1", "sa", "Альфа Дистрибуция", "кассир", today.AddHours(10), 0, 1250, 0, Array.Empty<SupplierReceiptLine>()) }, false, null,
            });
            UiShot.Settle(12);
            var head = (Grid)view.GetType().GetField("_head", Hidden)!.GetValue(view)!;
            List<string> Heads() => head.Children.OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            var status = Tr.T("Статус", "Абалы", "Status", "Durum", "Holat");
            Heads().Should().Contain(status, tag + " по умолчанию колонка видна");

            var button = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RegistryColumns");
            var flyout = (Flyout)button.Flyout!;
            flyout.ShowAt(button);
            UiShot.Settle(6);
            var panel = (StackPanel)((ScrollViewer)flyout.Content!).Content!;
            var box = panel.Children.OfType<CheckBox>().Single(c => Equals(c.Content, status));
            box.IsChecked.Should().BeTrue();
            box.IsChecked = false;
            UiShot.Settle(6);
            Heads().Should().NotContain(status, tag + " снятая галочка прячет колонку");
            Shot(window, "r1204-columns-" + tag);
            Problems(window, tag).Where(p => p.Contains("RegistryColumns")).Should().BeEmpty(tag);

            OwnerColumnPrefs.ResetForTests();
            OwnerColumnPrefs.IsHidden("purchases.docs", "status").Should().BeTrue("выбор запоминается в файле");

            panel.Children.OfType<Button>().Single(b => b is not CheckBox).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(6);
            Heads().Should().Contain(status, "«Показать все» возвращает колонку");
            OwnerColumnPrefs.IsHidden("purchases.docs", "status").Should().BeFalse();
            flyout.Hide();
        }
        finally
        {
            OwnerColumnPrefs.Reset("purchases.docs");
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task ProductCard_MarkupFollowsThePurchasePrice()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        StubOwner();
        await LoginOwnerAsync();
        var dialog = new ProductEditDialog(null!, Tile("rc1204-1", "Вода", "4600000000011"));
        try
        {
            dialog.ShowPurchase.Should().BeTrue("владелец видит закупку");
            var purchase = dialog.PurchasePrice;
            var markup = dialog.MarkupPercent;
            var price = dialog.Price;

            dialog.PurchasePrice = "65";
            dialog.Price.Should().Be(price, "цена продажи сама не меняется");
            dialog.MarkupPercent.Replace(',', '.').Should().Be("100");

            dialog.PurchasePrice = purchase;
            dialog.MarkupPercent.Should().Be(markup, "вернули закупку — вернулась прежняя наценка");
        }
        finally
        {
            dialog.Close();
        }
    }
}
