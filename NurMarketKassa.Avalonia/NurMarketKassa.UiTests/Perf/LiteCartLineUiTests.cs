using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.UiTests.Screens;
using NurMarketKassa.ViewModels.Main;
using Xunit;

namespace NurMarketKassa.UiTests.Perf;

/// <summary>2026-12-12 (Sunmi T2 Mini, касса «в 5–7 раз медленнее»; решение владельца «делай как считаешь»): в режиме «Слабое устройство» строка чека облегчённая
/// (BasketPanelView.axaml, шаблон LiteCartLine; редкие действия и количество — в меню по нажатию на строку, CartLineMenu). Тесты: (а) строка видна — название, «количество × цена», сумма, кнопка удаления ≥ 44 px,
/// ничего не обрезано и не налезает на 5 языках, в светлой и сенсорной теме, 1024×600 и 1366×768; (б) нажатие на строку открывает меню с теми же командами, «+»/«−» работают, удаление проходит
/// ту же двойную проверку; (в) переключение режима на лету; (г) замер «до/после» — число визуальных элементов строки (порог мягкий, по числу элементов, не по времени) и время добавления строки
/// (только в журнал %TEMP%\nurmarket-tests\kassa-cost.txt).</summary>
[Collection("UiScenarios")]
public sealed class LiteCartLineUiTests : IDisposable
{
    private readonly string? _savedShift = PosApp.ActiveShiftId;

    public LiteCartLineUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        UserPreferences.SetLowPerformanceMode(false);
        UserPreferences.Instance.LowPerformanceMode = false;
        LowPerformanceLive.SyncLiteStyles(false);
        SetShift(_savedShift);
    }

    private static NurMarketKassa.Ui.Shared.IAppSession Session => TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>();

    private static void SetShift(string? shiftId)
    {
        PosApp.ActiveShiftId = shiftId;
        Session.ActiveShiftId = shiftId;
    }

    private static BasketPanelViewModel Basket(Window main) => ((MainWindowViewModel)main.DataContext!).Basket;

    private static NurMarketKassa.Models.Pos.CatalogProductTileVm Tile(string id, string title, decimal price) =>
        new(id, title, price.ToString(CultureInfo.InvariantCulture) + " сом", false) { Unit = "шт" };

    /// <summary>Владелец из поддельного NurCRM с правом удаления позиций корзины (как в BasketAlignmentUiTests).</summary>
    private static async Task LoginOwnerAsync()
    {
        UiFake.Server.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"owner\",\"can_view_settings\":true,\"can_view_market_delete_cart_item\":true}}");
        UiFake.Server.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Кассир\",\"role\":\"owner\",\"can_view_settings\":true,\"can_view_market_delete_cart_item\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
    }

    private static async Task RestoreDefaultLoginAsync()
    {
        UiFake.Server.StubLogin();
        UiFake.Server.StubProfile();
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
    }

    private static async Task WithMainAsync(UiTheme theme, UiSize size, AppLanguage lang, bool lite, Func<MainWindow, BasketPanelViewModel, BasketPanelView, Task> body)
    {
        await TestHost.WarmAsync();
        await LoginOwnerAsync();
        SetShift(PosApp.ActiveShiftId is { Length: > 0 } open ? open : Guid.NewGuid().ToString());
        UiShot.Setup(theme, lang);
        UserPreferences.Instance.LowPerformanceMode = lite;
        LowPerformanceLive.SyncLiteStyles(lite);
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        using (var _ = UiShot.Render(main, size)) { }
        main.Activate();
        UiShot.Settle(10, 40);
        using var guard = UiRobot.Guard();
        try
        {
            var view = main.GetVisualDescendants().OfType<BasketPanelView>().First();
            await body(main, Basket(main), view);
        }
        finally
        {
            UiRobot.CloseAll();
            UiRobot.Main = null;
            main.Hide(); // закрытие окна кассы подвешивает хост Headless (как в BasketAlignmentUiTests) — прячем
            UiShot.Pump();
            UserPreferences.Instance.LowPerformanceMode = false;
            LowPerformanceLive.SyncLiteStyles(false);
            await RestoreDefaultLoginAsync();
        }
    }

    private static void AddLines(BasketPanelViewModel basket, int count, bool withLongTitle = true)
    {
        for (var i = 1; i <= count; i++)
        {
            var title = withLongTitle && i == 2 ? "Очень длинное название товара для проверки переноса в строке чека" : $"Товар {i}";
            basket.AddProductFromCatalog(Tile($"lite-t{i}", title, 10 * i));
        }
        UiShot.Settle(6, 30);
    }

    private static List<Border> Rows(Window main) =>
        main.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("cart-line") && b.IsEffectivelyVisible).ToList();

    private static ListBox CartList(BasketPanelView view) =>
        view.GetVisualDescendants().OfType<ListBox>().First(l => l.Classes.Contains("cart-list"));

    private static CartLineItemVm? SelectedCartLine(MainWindow main) =>
        (CartLineItemVm?)typeof(MainWindow).GetMethod("SelectedCartLine", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.Invoke(main, null);

    private static int ElementsOf(Visual root) => 1 + root.GetVisualDescendants().Count();

    private static Rect InWindow(Control c, Window w) => new(c.TranslatePoint(new Point(0, 0), w) ?? default, c.Bounds.Size);

    private static void Tap(Window main, Control c)
    {
        UiShot.Pump();
        var p = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), main) ?? throw new InvalidOperationException("Элемент вне окна");
        main.MouseDown(p, MouseButton.Left);
        main.MouseUp(p, MouseButton.Left);
        UiShot.Settle(3, 20);
    }

    /// <summary>Тап по пустой части строки — левее суммы и кнопки (по названию).</summary>
    private static void TapRowBody(Window main, Border row)
    {
        var title = row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("lite-title"));
        Tap(main, title);
    }

    // ───────────── (а) вид строки: видна, крупная, не обрезана, не налезает ─────────────

    public static IEnumerable<object[]> LayoutCases() =>
        from theme in new[] { UiTheme.Light, UiTheme.Touch }
        from size in new[] { new UiSize(1024, 600), new UiSize(1366, 768) }
        from lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek }
        select new object[] { theme, size.Width, size.Height, lang };

    [AvaloniaTheory]
    [MemberData(nameof(LayoutCases))]
    public async Task LiteLine_IsVisible_BigEnough_NotClipped_NotOverlapping(UiTheme theme, int width, int height, AppLanguage lang)
    {
        var tag = $"{theme} {width}x{height} {lang}";
        await WithMainAsync(theme, new UiSize(width, height), lang, lite: true, (main, basket, view) =>
        {
            AddLines(basket, 5);
            view.UsesLiteLines.Should().BeTrue($"в режиме «Слабое устройство» строки облегчённые ({tag})");
            var rows = Rows(main);
            rows.Count.Should().BeGreaterThanOrEqualTo(3, $"строки на экране ({tag})");
            foreach (var row in rows)
            {
                row.Classes.Contains("lite").Should().BeTrue();
                row.Bounds.Height.Should().BeGreaterThanOrEqualTo(44, $"строка не ниже 44 px — по ней попадают пальцем ({tag})");
                var texts = row.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text)).ToList();
                texts.Any(t => t.Classes.Contains("lite-title") && (t.Text ?? "").StartsWith("#", StringComparison.Ordinal)).Should().BeTrue($"название видно ({tag})");
                texts.Any(t => t.Classes.Contains("lite-sub") && (t.Text ?? "").Contains('×')).Should().BeTrue($"«количество × цена» видно ({tag})");
                texts.Any(t => t.Classes.Contains("lite-total")).Should().BeTrue($"сумма видна ({tag})");
                var delete = row.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("cart-delete"));
                delete.Bounds.Height.Should().BeGreaterThanOrEqualTo(44, $"кнопка удаления не ниже 44 px ({tag})");
                delete.Bounds.Width.Should().BeGreaterThanOrEqualTo(44, $"кнопка удаления не уже 44 px ({tag})");
                // ничего не выходит за строку
                var rowRect = InWindow(row, main);
                foreach (var t in texts)
                {
                    var r = InWindow(t, main);
                    r.Left.Should().BeGreaterThanOrEqualTo(rowRect.Left - 0.5, $"текст «{t.Text}» не левее строки ({tag})");
                    r.Right.Should().BeLessThanOrEqualTo(rowRect.Right + 0.5, $"текст «{t.Text}» не правее строки ({tag})");
                    r.Bottom.Should().BeLessThanOrEqualTo(rowRect.Bottom + 0.5, $"текст «{t.Text}» не ниже строки ({tag})");
                }
                // тексты без многоточия (сумма, плашки) шире своего поля не бывают; строка «цена × количество» с многоточием на этих данных тоже целиком
                foreach (var t in texts.Where(t => t.Classes.Contains("lite-total") || t.Classes.Contains("lite-sub") || t.Classes.Contains("lite-badge")))
                    NeedWidth(t).Should().BeLessThanOrEqualTo(t.Bounds.Width + 3, $"текст «{t.Text}» не обрезан ({tag})");
                // сумма и кнопка удаления не налезают друг на друга
                var total = InWindow(texts.First(t => t.Classes.Contains("lite-total")), main);
                total.Right.Should().BeLessThanOrEqualTo(InWindow(delete, main).Left + 0.5, $"сумма не под кнопкой удаления ({tag})");
                // 2026-12-13 (аудит 13.12, А-7): «+» в самой лёгкой строке — крупная, между суммой и корзиной, не налезает ни на то, ни на другое
                var plusInRow = row.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("cart-qty"));
                plusInRow.Bounds.Height.Should().BeGreaterThanOrEqualTo(44, $"«+» в строке не ниже 44 px ({tag})");
                plusInRow.Bounds.Width.Should().BeGreaterThanOrEqualTo(44, $"«+» в строке не уже 44 px ({tag})");
                var plusRect = InWindow(plusInRow, main);
                total.Right.Should().BeLessThanOrEqualTo(plusRect.Left + 0.5, $"сумма не под «+» ({tag})");
                plusRect.Right.Should().BeLessThanOrEqualTo(InWindow(delete, main).Left + 0.5, $"«+» не под кнопкой удаления ({tag})");
            }
            OverlapProbe.Find(CartList(view)).Should().BeEmpty($"элементы строк чека не налезают друг на друга ({tag})");
            return Task.CompletedTask;
        });
    }

    private static double NeedWidth(TextBlock t)
    {
        var typeface = new Typeface(t.FontFamily ?? FontFamily.Default, t.FontStyle, t.FontWeight, t.FontStretch);
        return new FormattedText(t.Text ?? "", CultureInfo.CurrentUICulture, t.FlowDirection, typeface, t.FontSize, null).Width;
    }

    // ───────────── (б) меню строки: те же команды, «+»/«−», удаление с теми же проверками, выделение для клавиш ─────────────

    [AvaloniaFact]
    public async Task LiteLine_Tap_OpensMenu_WithTheSameCommands_AndKeepsTheLineSelected()
    {
        await WithMainAsync(UiTheme.Touch, new UiSize(1366, 768), AppLanguage.Russian, lite: true, (main, basket, view) =>
        {
            AddLines(basket, 3, withLongTitle: false);
            var line = basket.Lines[0];
            var row = Rows(main).First(r => ReferenceEquals(r.DataContext, line));
            view.LineMenuContent.Should().BeNull("пока на строку не нажали, меню нет");

            TapRowBody(main, row);
            UiRobot.WaitFor(() => view.LineMenuContent is not null).Should().BeTrue("нажатие на строку открывает меню строки");
            view.SelectedLine.Should().BeSameAs(line, "строка выделена — клавиши «−» и Delete работают по ней, как и в обычном виде");
            SelectedCartLine(main).Should().BeSameAs(line, "окно кассы берёт для клавиш ту же строку");

            var menu = view.LineMenuContent!;
            var buttons = menu.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
            var discount = buttons.Single(b => b.Command is not null && ReferenceEquals(b.Command, line.DiscountCommand));
            discount.CommandParameter.Should().BeSameAs(line, "скидка — та же команда строки с той же строкой в параметре");
            discount.Bounds.Height.Should().BeGreaterThanOrEqualTo(44);
            var plus = menu.GetVisualDescendants().OfType<RepeatButton>().Single(b => ReferenceEquals(b.Command, line.IncreaseCommand));
            var minus = menu.GetVisualDescendants().OfType<RepeatButton>().Single(b => ReferenceEquals(b.Command, line.DecreaseCommand));
            plus.Bounds.Height.Should().BeGreaterThanOrEqualTo(44);
            minus.Bounds.Height.Should().BeGreaterThanOrEqualTo(44);

            Tap(main, plus);
            UiRobot.WaitFor(() => basket.Lines.Any(l => l.ItemId == line.ItemId && l.Quantity > 1.5)).Should().BeTrue("«+» в меню увеличивает количество той же командой");
            view.LineMenuContent.Should().NotBeNull("меню остаётся открытым после «+»");
            ((CartLineItemVm)view.LineMenuContent!.Content!).Quantity.Should().BeApproximately(2, 1e-6, "меню переключилось на пересобранную строку");
            var box = view.LineMenuContent!.GetVisualDescendants().OfType<TextBox>().First();
            box.Text.Should().Be("2", "поле количества в меню показывает новое количество");

            var minus2 = view.LineMenuContent!.GetVisualDescendants().OfType<RepeatButton>().Single(b => b.Command is not null && b.Classes.Contains("cart-qty") && b.Bounds.Left < box.Bounds.Left);
            Tap(main, minus2);
            UiRobot.WaitFor(() => basket.Lines.Any(l => l.ItemId == line.ItemId && l.Quantity < 1.5)).Should().BeTrue("«−» возвращает количество");
            return Task.CompletedTask;
        });
    }

    /// <summary>2026-12-13 (аудит 13.12, А-7): кассир набирает количество в поле меню строки, а в это время чек пересобирается в фоне (здесь — убрали другую позицию, номер строки сменился,
    /// модель создала новый объект строки). Набранное «12» не должно пропасть, не должно примениться само, фокус и курсор остаются в поле, а Enter потом применяет именно «12».</summary>
    [AvaloniaFact]
    public async Task LiteLine_TypedQuantity_SurvivesBackgroundRebuild_AndFocusStays()
    {
        await WithMainAsync(UiTheme.Touch, new UiSize(1366, 768), AppLanguage.Russian, lite: true, (main, basket, view) =>
        {
            AddLines(basket, 2, withLongTitle: false);
            var other = basket.Lines[1]; // «Товар 1» — первый отсканированный
            var line = basket.Lines[0];  // «Товар 2» — сверху
            var row = Rows(main).First(r => ReferenceEquals(r.DataContext, line));
            TapRowBody(main, row);
            UiRobot.WaitFor(() => view.LineMenuContent is not null).Should().BeTrue();
            var box = view.LineMenuContent!.GetVisualDescendants().OfType<TextBox>().First();
            box.Focus();
            UiShot.Settle(2, 20);
            box.Text = "12";
            box.CaretIndex = 2;
            line.QuantityInput.Should().Be("12", "набранный текст лежит в строке, но ещё не применён");
            line.Quantity.Should().BeApproximately(1, 1e-6);

            // фоновая пересборка: убрали первую позицию — у оставшейся новый номер, модель собирает новый объект строки
            TestHost.Services.GetRequiredService<NurMarketKassa.Interfaces.ICartService>().RemoveItem(other.ItemId);
            basket.RefreshFromCart();
            UiShot.Settle(4, 30);

            basket.Lines.Should().HaveCount(1);
            var fresh = basket.Lines[0];
            fresh.ItemId.Should().Be(line.ItemId);
            fresh.Quantity.Should().BeApproximately(1, 1e-6, "количество само не применилось — «1» из «12» не ушло в чек");
            fresh.QuantityInput.Should().Be("12", "недонабранное количество перенесено на новую строку");
            ((CartLineItemVm)view.LineMenuContent!.Content!).Should().BeSameAs(fresh, "меню переключилось на новую строку");
            var box2 = view.LineMenuContent!.GetVisualDescendants().OfType<TextBox>().First();
            box2.Text.Should().Be("12", "в поле меню по-прежнему набранное число");
            box2.IsFocused.Should().BeTrue("фокус вернулся в новое поле — кассир продолжает набор");
            box2.CaretIndex.Should().Be(2, "курсор на прежнем месте");

            fresh.SetQuantityCommand!.Execute(fresh);
            UiRobot.WaitFor(() => basket.Lines.Any(l => l.ItemId == fresh.ItemId && Math.Abs(l.Quantity - 12) < 1e-6)).Should().BeTrue("Enter применяет набранные «12»");
            return Task.CompletedTask;
        });
    }

    /// <summary>2026-12-13 (аудит 13.12, А-7): пока кассир набирает количество, в чек пробили другой товар — строка с недонабранным текстом остаётся тем же объектом, текст на месте.</summary>
    [AvaloniaFact]
    public async Task LiteLine_TypedQuantity_IsKept_WhenAnotherItemIsScanned()
    {
        await WithMainAsync(UiTheme.Touch, new UiSize(1366, 768), AppLanguage.Russian, lite: true, (main, basket, view) =>
        {
            AddLines(basket, 2, withLongTitle: false);
            var line = basket.Lines[0];
            var row = Rows(main).First(r => ReferenceEquals(r.DataContext, line));
            TapRowBody(main, row);
            UiRobot.WaitFor(() => view.LineMenuContent is not null).Should().BeTrue();
            var box = view.LineMenuContent!.GetVisualDescendants().OfType<TextBox>().First();
            box.Text = "7";
            box.Text = "75";
            line.QuantityInput.Should().Be("75");

            basket.AddProductFromCatalog(Tile("lite-t9", "Товар 9", 90));
            UiShot.Settle(4, 30);

            basket.Lines.Should().HaveCount(3);
            var kept = basket.Lines.Single(l => l.ItemId == line.ItemId);
            kept.Quantity.Should().BeApproximately(1, 1e-6);
            kept.QuantityInput.Should().Be("75", "скан другого товара не затирает набранное");
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task LiteLine_Delete_NeedsTheSameDoubleTap()
    {
        await WithMainAsync(UiTheme.Light, new UiSize(1366, 768), AppLanguage.Russian, lite: true, (main, basket, view) =>
        {
            AddLines(basket, 3, withLongTitle: false);
            var old = basket.Lines[2];
            Button DeleteOf(CartLineItemVm l) => Rows(main).First(r => ReferenceEquals(r.DataContext, l)).GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("cart-delete"));
            UiDrive.Click(main, DeleteOf(old));
            DeleteOf(old).Classes.Contains("armed").Should().BeTrue("первое нажатие только «взводит» кнопку: «Удалить?»");
            basket.Lines.Count.Should().Be(3, "от первого нажатия строка не удаляется");
            view.LineMenuContent.Should().BeNull("нажатие на кнопку внутри строки не открывает меню");
            UiDrive.Click(main, DeleteOf(old));
            UiRobot.WaitFor(() => basket.Lines.Count == 2).Should().BeTrue($"второе нажатие удаляет строку командой удаления (сообщение «{basket.CartMessage}»)");
            basket.Lines.Any(l => l.ItemId == old.ItemId).Should().BeFalse();
            return Task.CompletedTask;
        });
    }

    // ───────────── (в) переключение режима на лету ─────────────

    [AvaloniaFact]
    public async Task LowPerformanceMode_SwitchesTheLineTemplate_OnTheFly()
    {
        await WithMainAsync(UiTheme.Touch, new UiSize(1366, 768), AppLanguage.Russian, lite: false, (main, basket, view) =>
        {
            AddLines(basket, 12);
            view.UsesLiteLines.Should().BeFalse("в обычном режиме строки обычные");
            var normalRow = Rows(main)[0];
            normalRow.Classes.Contains("lite").Should().BeFalse();
            var normalElements = ElementsOf(normalRow);
            var normalTotal = ElementsOf(CartList(view));

            var switchMs = new List<double>();
            var liteElements = 0;
            var liteTotal = 0;
            for (var round = 0; round < 3; round++)
            {
                var sw = Stopwatch.StartNew();
                UserPreferences.SetLowPerformanceMode(true);
                UiShot.Pump();
                UiShot.Pump();
                sw.Stop();
                switchMs.Add(sw.Elapsed.TotalMilliseconds);
                UiShot.Settle(3, 20);
                view.UsesLiteLines.Should().BeTrue("режим включили — строки стали облегчёнными без перезапуска");
                basket.Lines.Count.Should().Be(12, "чек при смене вида не меняется");
                var liteRow = Rows(main)[0];
                liteRow.Classes.Contains("lite").Should().BeTrue();
                liteElements = ElementsOf(liteRow);
                liteTotal = ElementsOf(CartList(view));

                UserPreferences.SetLowPerformanceMode(false);
                UiShot.Settle(3, 20);
                view.UsesLiteLines.Should().BeFalse("режим выключили — строки снова обычные");
                Rows(main)[0].Classes.Contains("lite").Should().BeFalse();
                ElementsOf(Rows(main)[0]).Should().Be(normalElements, "обычная строка после возврата та же, что была");
                basket.Lines.Count.Should().Be(12);
            }
            Log($"Строка чека (1366×768 Touch, 12 строк): визуальных элементов в одной строке — обычная {normalElements}, лёгкая {liteElements}; во всём списке — обычный {normalTotal}, лёгкий {liteTotal}; смена шаблона на лету (12 строк, медиана) {Median(switchMs):0} мс");
            liteElements.Should().BeLessThanOrEqualTo((int)(normalElements * 0.6), "лёгкая строка заметно меньше обычной (мягкий порог по числу элементов)");
            return Task.CompletedTask;
        });
    }

    // ───────────── (г) замер «до/после»: добавление строки и число элементов ─────────────

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddingLines_Measure(bool lite)
    {
        await WithMainAsync(UiTheme.Touch, new UiSize(1366, 768), AppLanguage.Russian, lite, (main, basket, view) =>
        {
            var times = new List<double>();
            for (var i = 1; i <= 14; i++)
            {
                var sw = Stopwatch.StartNew();
                basket.AddProductFromCatalog(Tile($"lite-m{i}", $"Товар для замера {i}", 10 * i));
                UiShot.Pump();
                UiShot.Pump();
                sw.Stop();
                if (i >= 3)
                    times.Add(sw.Elapsed.TotalMilliseconds);
            }
            UiShot.Settle(4, 20);
            view.UsesLiteLines.Should().Be(lite);
            var rows = Rows(main);
            var perRow = rows.Count == 0 ? 0 : rows.Select(ElementsOf).OrderBy(x => x).ElementAt(rows.Count / 2);
            Log($"Добавление строки в чек (1366×768 Touch, строки 3–14, медиана): {(lite ? "лёгкая строка" : "обычная строка")} — {Median(times):0.0} мс; элементов в строке {perRow}; всего в списке {ElementsOf(CartList(view))}");
            perRow.Should().BeGreaterThan(0);
            return Task.CompletedTask;
        });
    }

    private static double Median(IEnumerable<double> values)
    {
        var list = values.OrderBy(x => x).ToList();
        return list[list.Count / 2];
    }

    private static void Log(string line)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "kassa-cost.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | {line}{Environment.NewLine}");
        }
        catch
        {
            // журнал замеров не должен ронять тест
        }
    }
}
