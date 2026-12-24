using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-21 («И наименование и цена не на одном уровне!», фото сенсорной кассы): окно кассы в Avalonia.Headless. (а) строка товара в чеке — название «#1. …» и сумма справа
/// сверху строки, на одной высоте (одна высота строки текста); (б) панель «Ещё» — все плитки одной ширины и одной высоты, подпись по центру и целиком (в том числе «Печать последнего чека» в две строки);
/// (в) плитка каталога и таблица — цена и название на одном уровне со своим рядом. 1024×600 и 1366×768, ru / ky, светлая, тёмная и сенсорная темы.
/// Снимки для глаз: %TEMP%\nurmarket-tests\ui-actual\basket-*.png.</summary>
[Collection("UiScenarios")]
public sealed class BasketAlignmentUiTests : IDisposable
{
    private readonly string? _savedShift = PosApp.ActiveShiftId;

    public BasketAlignmentUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        SetShift(_savedShift);
    }

    private static NurMarketKassa.Ui.Shared.IAppSession Session => TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>();

    private static void SetShift(string? shiftId)
    {
        PosApp.ActiveShiftId = shiftId;
        Session.ActiveShiftId = shiftId;
    }

    public static IEnumerable<object[]> Cases() =>
        from theme in new[] { UiTheme.Light, UiTheme.Dark, UiTheme.Touch }
        from size in new[] { new UiSize(1024, 600), new UiSize(1366, 768) }
        from lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz }
        select new object[] { theme, size.Width, size.Height, lang };

    private static void Save(Window window, string name)
    {
        using var shot = UiShot.Render(window);
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, name + ".png"), data.ToArray());
    }

    private static BasketPanelViewModel Basket(Window main) => ((MainWindowViewModel)main.DataContext!).Basket;

    private static Rect InWindow(Control c, Window w) =>
        new(c.TranslatePoint(new Point(0, 0), w) ?? default, c.Bounds.Size);

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task Basket_Line_And_MorePanel_AreAligned(UiTheme theme, int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        SetShift(PosApp.ActiveShiftId is { Length: > 0 } open ? open : Guid.NewGuid().ToString());
        UiShot.Setup(theme, lang);
        var size = new UiSize(width, height);
        var tag = $"{theme} {width}x{height} {lang}";
        var slug = $"basket-{theme.ToString().ToLowerInvariant()}-{(lang == AppLanguage.Kyrgyz ? "ky" : "ru")}-{width}x{height}";
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        using (var _ = UiShot.Render(main, size)) { }
        main.Activate();
        UiShot.Settle(10, 40);
        using var guard = UiRobot.Guard();
        try
        {
            var tile = UiRobot.WaitFor(() => FindTile(main, "Хлеб") is not null, 8000) ? FindTile(main, "Хлеб")! : throw new InvalidOperationException("Нет плитки «Хлеб»: " + tag);
            UiDrive.Click(main, tile);
            UiRobot.WaitFor(() => Basket(main).Lines.Count == 1).Should().BeTrue($"товар добавлен в чек ({tag})");
            UiShot.Settle(6, 30);

            // (а) строка товара: название и сумма — одна высота строки, один верх.
            var line = main.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("cart-line") && b.IsEffectivelyVisible);
            // 2026-12-24 (аудит кассы №13, Д-7): в строке в одну линию на 1024×600 название без «#1.» — ищем по классу названия, проверяем текст отдельно.
            var title = line.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Classes.Contains("line-title"));
            (title.Text ?? "").Should().Contain("Хлеб", $"название товара в строке ({tag})");
            var amount = line.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Classes.Contains("num"));
            var titleRect = InWindow(title, main);
            var amountRect = InWindow(amount, main);
            amountRect.Top.Should().BeApproximately(titleRect.Top, 1.5, $"название и сумма сверху строки на одном уровне ({tag})");
            amount.Bounds.Height.Should().BeApproximately(title.Bounds.Height, 1.5, $"одна высота строки текста у названия и суммы ({tag})");
            Save(main, slug + "-line");

            // (б) панель «Ещё»: плитки одной ширины и высоты, подпись по центру.
            Basket(main).IsMoreActionsVisible = true;
            UiShot.Settle(8, 40);
            var view = main.GetVisualDescendants().OfType<NurMarketKassa.AvaloniaHost.Views.Main.Controls.BasketPanelView>().First();
            var grid = view.MoreActionsGrid;
            var tiles = grid.Children.OfType<Button>().Where(b => b.IsVisible).ToList();
            tiles.Count.Should().BeGreaterThanOrEqualTo(7, $"в «Ещё» все плитки на месте ({tag})");
            var h0 = tiles[0].Bounds.Height;
            var w0 = tiles[0].Bounds.Width;
            foreach (var b in tiles)
            {
                b.Bounds.Height.Should().BeApproximately(h0, 1, $"плитки одной высоты ({tag})");
                b.Bounds.Width.Should().BeApproximately(w0, 1, $"плитки одной ширины ({tag})");
                var label = b.GetVisualDescendants().OfType<TextBlock>().First();
                label.Bounds.Height.Should().BeLessThanOrEqualTo(b.Bounds.Height, $"подпись целиком в плитке «{label.Text}» ({tag})");
                label.Bounds.Width.Should().BeLessThanOrEqualTo(b.Bounds.Width, $"подпись не шире плитки «{label.Text}» ({tag})");
                var lc = InWindow(label, main).Center;
                var bc = InWindow(b, main).Center;
                lc.Y.Should().BeApproximately(bc.Y, 2, $"подпись по центру плитки по вертикали «{label.Text}» ({tag})");
                lc.X.Should().BeApproximately(bc.X, 2, $"подпись по центру плитки по горизонтали «{label.Text}» ({tag})");
            }
            // «Печать последнего чека» не рвёт ряд: в одной строке сетки у плиток один верх.
            var rows = tiles.GroupBy(b => (int)Math.Round(InWindow(b, main).Top / 4)).Select(g => g.Count()).ToList();
            rows.Count.Should().BeLessThanOrEqualTo(2, $"7–8 плиток — два ряда по 4 ({tag})");
            Save(main, slug + "-more");
            Basket(main).IsMoreActionsVisible = false;
            UiShot.Settle(3);

            // (в) плитка каталога: цена на одном уровне у всех плиток ряда (нижний край блока цены).
            var priceBlocks = main.GetVisualDescendants().OfType<TextBlock>()
                .Where(t => t.IsEffectivelyVisible && t.Classes.Contains("num") && t.FindAncestorOfType<NurMarketKassa.AvaloniaHost.Views.Main.Controls.CatalogPanelView>() is not null)
                .Select(t => InWindow(t, main)).ToList();
            foreach (var row in priceBlocks.GroupBy(r => (int)Math.Round(r.Top / 40)).Where(g => g.Count() > 1))
                (row.Max(r => r.Bottom) - row.Min(r => r.Bottom)).Should().BeLessThanOrEqualTo(2.5, $"цены одного ряда плиток каталога на одном уровне ({tag})");
        }
        finally
        {
            UiRobot.CloseAll();
            UiRobot.Main = null;
            main.Hide(); // 2026-11-21: закрытие окна кассы подвешивает хост Headless (как в KassaLookGalleryTests) — прячем
            UiShot.Pump();
        }
    }

    // ───────────── 2026-11-29 (жалоба «товар долго лежит в корзине — в редких случаях трудно удалить»): удаление строки чека ─────────────

    private static NurMarketKassa.Models.Pos.CatalogProductTileVm CartTile(string id, string title, decimal price) =>
        new(id, title, price.ToString(System.Globalization.CultureInfo.InvariantCulture) + " сом", false) { Unit = "шт" };

    private static Button DeleteButtonOf(Window main, CartLineItemVm line) =>
        main.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("cart-delete") && ReferenceEquals(b.DataContext, line) && b.IsEffectivelyVisible)
        ?? throw new InvalidOperationException($"Нет кнопки «корзина» у строки «{line.Title}»");

    /// <summary>То, что делает пересборка чека (SyncLinesFromCart): новый объект строки с тем же ItemId и другой подписью (акция, лимит остатка, артикул).</summary>
    private static CartLineItemVm Rebuilt(CartLineItemVm old, string note) => new()
    {
        ItemNumber = old.ItemNumber, ItemId = old.ItemId, ProductId = old.ProductId, Barcode = old.Barcode, Title = old.Title, Unit = old.Unit, UnitPrice = old.UnitPrice,
        Quantity = old.Quantity, LineTotal = old.LineTotal, PriceNote = note,
        RemoveCommand = old.RemoveCommand, IncreaseCommand = old.IncreaseCommand, DecreaseCommand = old.DecreaseCommand, SetQuantityCommand = old.SetQuantityCommand,
        RemoveBusyNotice = old.RemoveBusyNotice,
    };

    /// <summary>Владелец из поддельного NurCRM: у роли «owner» есть право «Удаление позиций из корзины» (в стенде право выдаётся флагом can_view_market_delete_cart_item: роль владельца сама прав не даёт, без флага удаление строки показывает «Нет права»).</summary>
    private static async Task LoginOwnerForCartAsync()
    {
        UiFake.Server.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"owner\",\"can_view_settings\":true,\"can_view_market_delete_cart_item\":true}}");
        UiFake.Server.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"owner\",\"can_view_settings\":true,\"can_view_market_delete_cart_item\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
    }

    /// <summary>Возвращает стендовый вход по умолчанию: «владелец» из LoginOwnerForCartAsync (только флаги корзины) остался бы общим для следующих тестов и менял бы, например, меню в снимке «owner-shell».</summary>
    private static async Task RestoreDefaultLoginAfterCartAsync()
    {
        UiFake.Server.StubLogin();
        UiFake.Server.StubProfile();
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
    }

    private async Task WithCartAsync(UiTheme theme, UiSize size, Func<MainWindow, BasketPanelViewModel, Task> body)
    {
        await TestHost.WarmAsync();
        await LoginOwnerForCartAsync();
        SetShift(PosApp.ActiveShiftId is { Length: > 0 } open ? open : Guid.NewGuid().ToString());
        UiShot.Setup(theme, AppLanguage.Russian);
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        using (var _ = UiShot.Render(main, size)) { }
        main.Activate();
        UiShot.Settle(10, 40);
        using var guard = UiRobot.Guard();
        try
        {
            var basket = Basket(main);
            basket.AddProductFromCatalog(CartTile("cart-t1", "Товар один", 10));
            basket.AddProductFromCatalog(CartTile("cart-t2", "Товар два", 20));
            basket.AddProductFromCatalog(CartTile("cart-t3", "Товар три", 30));
            UiShot.Settle(6, 30);
            basket.Lines.Count.Should().Be(3, "три разных товара — три строки (новые сверху)");
            await body(main, basket);
        }
        finally
        {
            UiRobot.CloseAll();
            UiRobot.Main = null;
            main.Hide();
            UiShot.Pump();
            await RestoreDefaultLoginAfterCartAsync();
        }
    }

    [AvaloniaFact]
    public async Task CartDelete_SecondClick_RemovesTheLine_EvenIfTheReceiptWasRebuiltBetweenClicks()
    {
        await WithCartAsync(UiTheme.Light, new UiSize(1366, 768), (main, basket) =>
        {
            var old = basket.Lines[2]; // самая старая строка внизу списка
            var first = DeleteButtonOf(main, old);
            UiDrive.Click(main, first);
            first.Classes.Contains("armed").Should().BeTrue("первое нажатие «взводит» кнопку: «Удалить?»");
            basket.Lines.Count.Should().Be(3, "от первого нажатия строка не удаляется");

            // между нажатиями чек пересобрался (ответ сервера по акциям, лимит остатка, скан): у строки НОВЫЙ объект с тем же ItemId.
            // Раньше сравнение шло по ссылке — второе нажатие снова только «взводило» кнопку, и удалить строку не получалось.
            var rebuilt = Rebuilt(old, "Акция «2+1»: −5,00");
            basket.Lines[2] = rebuilt;
            UiShot.Settle(4, 30);
            var second = DeleteButtonOf(main, rebuilt);
            UiDrive.Click(main, second);

            UiRobot.WaitFor(() => basket.Lines.Count == 2).Should().BeTrue($"второе нажатие по пересобранной строке удаляет её (сообщение «{basket.CartMessage}»)");
            basket.Lines.Any(l => l.ItemId == old.ItemId).Should().BeFalse();
            basket.Lines.Select(l => l.Title).Should().BeEquivalentTo(["Товар три", "Товар два"], "две других строки на месте");
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task CartDelete_ClickOnAnotherLine_ReArms_InsteadOfDeleting()
    {
        await WithCartAsync(UiTheme.Light, new UiSize(1366, 768), (main, basket) =>
        {
            UiDrive.Click(main, DeleteButtonOf(main, basket.Lines[2]));
            UiDrive.Click(main, DeleteButtonOf(main, basket.Lines[1])); // другая строка — не подтверждение, удалять нельзя
            UiShot.Settle(4, 30);
            basket.Lines.Count.Should().Be(3, "нажатие на другую строку только взводит её");
            DeleteButtonOf(main, basket.Lines[1]).Classes.Contains("armed").Should().BeTrue();
            DeleteButtonOf(main, basket.Lines[2]).Classes.Contains("armed").Should().BeFalse("прежняя строка снова обычная");
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void CartDelete_ArmingRule_IsByItemIdAndThreeSeconds()
    {
        var type = typeof(MainWindow).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts.LayoutCartDelete")!;
        bool Confirmed(object? armed, DateTime at, object? line, DateTime now) =>
            (bool)type.GetMethod("IsConfirmed", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [armed, at, line, now])!;
        var t0 = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var a = new CartLineItemVm { ItemId = "line-1" };
        var sameIdNewObject = new CartLineItemVm { ItemId = "line-1" };
        var other = new CartLineItemVm { ItemId = "line-2" };
        Confirmed(a, t0, a, t0.AddSeconds(1)).Should().BeTrue("тот же объект");
        Confirmed(a, t0, sameIdNewObject, t0.AddSeconds(1)).Should().BeTrue("строку пересобрали (новый объект, тот же ItemId) — это та же строка");
        Confirmed(a, t0, sameIdNewObject, t0.AddSeconds(3)).Should().BeFalse("прошло 3 секунды — взвод снят");
        Confirmed(a, t0, other, t0.AddSeconds(1)).Should().BeFalse("другая строка");
        Confirmed(null, t0, a, t0.AddSeconds(1)).Should().BeFalse("ничего не взведено");
        Confirmed(new CartLineItemVm { ItemId = "" }, t0, new CartLineItemVm { ItemId = "" }, t0.AddSeconds(1)).Should().BeFalse("у строки без ItemId сравнивать нечем — только по ссылке");
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CartList_InTouchMode_LeavesRoomForTheScrollBarNextToTheDeleteButton(bool touch)
    {
        await WithCartAsync(UiTheme.Touch, new UiSize(1024, 768), (main, basket) =>
        {
            try
            {
                TouchFit.Register();
                TouchFit.ForcedForTests = touch;
                if (touch)
                    TouchFit.Walk(main);
                else
                    TouchFit.Release(main);
                UiShot.Settle(6, 30);
                var scroll = main.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Classes.Contains("cart-scroll") && s.IsEffectivelyVisible);
                scroll.Padding.Right.Should().Be(touch ? 16 : 0, "в сенсорном режиме справа от строк чека свободно 16 точек под полосу прокрутки");
                var button = DeleteButtonOf(main, basket.Lines[0]);
                var rect = new Rect(button.Bounds.Size).TransformToAABB(button.TransformToVisual(scroll)!.Value);
                if (touch)
                    rect.Right.Should().BeLessThanOrEqualTo(scroll.Bounds.Width - 16 + 0.5, "кнопка «корзина» не под полосой прокрутки");
            }
            finally
            {
                TouchFit.ResetForTests();
            }
            return Task.CompletedTask;
        });
    }

    private static TextBlock? FindTile(Window main, string title) =>
        main.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.IsEffectivelyVisible && t.Text == title
            && t.FindAncestorOfType<NurMarketKassa.AvaloniaHost.Views.Main.Controls.CatalogPanelView>() is not null);
}
