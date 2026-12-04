using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels;
using NurMarketKassa.ViewModels.Main;
using Xunit;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (живая проверка 1.18.2: своя клавиатура на 1920×1080 закрывала «Оплатить» и «Отмену», в кассе — «Оплатить», «Удалить чек», страницы и «Итого»;
/// щелчок по заполненной «Получено» вставлял набор в середину; «▶» в конце суммы переключала на «Безналичные»). Размеры — рабочая область: 1920×1080 при 100 % и 125 %,
/// 1366×768, 1024×768.</summary>
[Collection("UiScenarios")]
public sealed class OwnKeyboardPlacementUiTests : IDisposable
{
    private readonly bool _saved = UserPreferences.Instance.OwnScreenKeyboard;

    private static NurMarketKassa.Ui.Shared.IAppSession Session => TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>();

    public OwnKeyboardPlacementUiTests() => TestHost.Ensure();

    public void Dispose()
    {
        OwnKeyboard.Close();
        OwnKeyboard.WorkingAreaForTests = null;
        ModalShell.WorkingAreaForTests = null;
        UserPreferences.Instance.OwnScreenKeyboard = _saved;
        UiShot.Pump();
    }

    public static IEnumerable<object[]> Areas() => new[]
    {
        new object[] { 1920, 1032 }, new object[] { 1536, 824 }, new object[] { 1366, 728 }, new object[] { 1024, 728 },
    };

    /// <summary>Элемент целиком над клавиатурой, внутри своего окна и нажимается (в его середине — он сам, а не обрезок).</summary>
    private static string? Unreachable(Window window, Control control, string what)
    {
        if (!control.IsEffectivelyVisible)
            return $"{what}: не виден";
        if (control.Bounds.Height < 24 || control.Bounds.Width < 24)
            return $"{what}: сжат до {control.Bounds.Width:0}x{control.Bounds.Height:0}";
        var keyboardTop = OwnKeyboard.Occupied!.Value.Y;
        var bottom = control.PointToScreen(new Point(0, control.Bounds.Height)).Y;
        if (bottom > keyboardTop + 1)
            return $"{what}: низ {bottom} под клавиатурой (верх {keyboardTop})";
        if (control.PointToScreen(default).Y < 0)
            return $"{what}: выше экрана";
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        var low = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height - 3), window)!.Value;
        foreach (var point in new[] { center, low })
            if (window.GetVisualAt(point) is not { } hit || !hit.GetSelfAndVisualAncestors().Contains(control))
                return $"{what}: в точке {point} не он ({window.GetVisualAt(point)?.GetType().Name ?? "пусто"}), окно {window.ClientSize}";
        return null;
    }

    /// <summary>Кадр окна — для глаз, если задана папка NURMARKET_KB_SHOTS (эталоны не трогаются).</summary>
    private static void Frame(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("NURMARKET_KB_SHOTS") is not { Length: > 0 } folder)
            return;
        using var bitmap = window.CaptureRenderedFrame();
        bitmap?.Save(Path.Combine(folder, name + ".png"));
    }

    private static async Task<(MainWindow Main, MainWindowViewModel Vm, Action Restore)> TillAsync(int width, int height)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var savedShift = PosApp.ActiveShiftId;
        var seed = CatalogCacheService.Products.ToList();
        PosApp.ActiveShiftId = Session.ActiveShiftId = savedShift is { Length: > 0 } open ? open : Guid.NewGuid().ToString();
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        // касса в XAML развёрнута — в Headless это экран стенда; ставим обычное окно нужного размера (клавиатура всё равно считает кассу окном «на весь экран»)
        UiShot.Render(main, new UiSize(width, height)).Dispose();
        main.Activate();
        UiShot.Settle(10, 40);
        // при запуске касса сама разворачивается (PlaceOnPrimaryScreen), иногда позже показа — ставим размер, пока не удержится
        for (var attempt = 0; attempt < 10 && (main.ClientSize != new Size(width, height) || attempt < 2); attempt++)
        {
            main.WindowState = WindowState.Normal;
            main.Width = width;
            main.Height = height;
            main.Position = default;
            UiShot.Settle(5, 60);
        }
        main.ClientSize.Should().Be(new Size(width, height), "касса нужного размера");
        var vm = (MainWindowViewModel)main.DataContext!;
        TestHost.Services.GetRequiredService<ICartService>().ResetForNewReceipt();
        vm.Basket.ClearTrainingReceipt();
        // много товаров — внизу каталога есть страницы
        var many = seed.Concat(Enumerable.Range(1, 120).Select(i =>
        {
            var tile = new CatalogProductTileVm("kb-" + i, "Товар клавиатуры " + i, "10.00 сом", false) { Unit = "шт", Quantity = 5 };
            ProductUnitNormalizer.ApplyToTile(tile);
            return tile;
        })).ToList();
        typeof(CatalogPanelViewModel).GetMethod("PublishProducts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(vm.Catalog, [many, false]);
        vm.Catalog.SearchText = "";
        UiShot.Settle(6, 30);
        var bread = seed.First();
        vm.Catalog.SelectProductCommand.Execute(bread);
        UiRobot.WaitFor(() => vm.Basket.Lines.Count > 0, 5000).Should().BeTrue("в чеке есть товар");
        UiShot.Settle(6, 30);
        return (main, vm, () =>
        {
            vm.Catalog.SearchText = "";
            vm.Basket.ClearTrainingReceipt();
            TestHost.Services.GetRequiredService<ICartService>().ResetForNewReceipt();
            PosApp.ActiveShiftId = Session.ActiveShiftId = savedShift;
            UiRobot.CloseTill(main);
        });
    }

    [AvaloniaTheory]
    [MemberData(nameof(Areas))]
    public async Task Till_PayDeleteAndPages_StayAboveTheKeyboard(int width, int height)
    {
        var (main, vm, restore) = await TillAsync(width, height);
        try
        {
            var search = main.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "ProductSearchBox" && t.IsEffectivelyVisible);
            Button ByCommand(System.Windows.Input.ICommand command) =>
                main.GetVisualDescendants().OfType<Button>().First(b => ReferenceEquals(b.Command, command) && b.IsEffectivelyVisible);
            var pay = ByCommand(vm.Basket.PayCommand);
            var delete = ByCommand(vm.Basket.DeleteReceiptCommand);
            var next = main.GetVisualDescendants().OfType<Button>().First(b => b.Name == "NextPageButton" && b.IsEffectivelyVisible);
            var padding = main.Padding;
            var payBefore = pay.PointToScreen(default);

            UserPreferences.Instance.OwnScreenKeyboard = true;
            OwnKeyboard.WorkingAreaForTests = new PixelRect(0, 0, width, height);
            search.Focus();
            UiShot.Pump();
            OwnKeyboard.Show(search);
            UiShot.Settle(8, 30);

            OwnKeyboard.IsShown.Should().BeTrue();
            var problems = new[]
            {
                Unreachable(main, pay, "«Оплатить»"), Unreachable(main, delete, "«Удалить чек»"), Unreachable(main, next, "«Вперёд»"), Unreachable(main, search, "поиск"),
            }.Where(p => p is not null).ToList();
            Frame(main, $"till-{width}");
            problems.Should().BeEmpty($"касса {width}x{height}, клавиатура {OwnKeyboard.Occupied}");

            OwnKeyboard.Hide();
            UiShot.Settle(6, 30);
            main.Padding.Should().Be(padding, "клавиатуру спрятали — касса как была");
            pay.PointToScreen(default).Should().Be(payBefore);
        }
        finally
        {
            restore();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Areas))]
    public async Task PaymentWindow_PayAndCancelStayAboveTheKeyboard_FirstTypingReplaces_RightArrowKeepsCash(int width, int height)
    {
        var (main, _, restore) = await TillAsync(width, height);
        CheckoutDialog? dialog = null;
        try
        {
            var vm = new CheckoutViewModel(new CartTotalsCalculator.CartTotals { Subtotal = 150, TotalDue = 150, LineCount = 2 }, "", "") { IsPrintReceiptEnabled = false };
            dialog = new CheckoutDialog(vm, TestHost.Services.GetRequiredService<IDialogService>());
            dialog.DockTo(main).Should().BeTrue();
            _ = dialog.ShowDialog<bool?>(main);
            UiShot.Settle(8, 30);
            var pay = UiDrive.Find<Button>(dialog, "PayButton");
            var cancel = dialog.GetVisualDescendants().OfType<Button>().First(b => b.IsCancel && b.IsEffectivelyVisible && b.Classes.Contains("modal-cancel"));
            var amount = UiDrive.Find<TextBox>(dialog, "CashReceivedBox");
            var sizeBefore = dialog.Bounds.Size;
            var positionBefore = dialog.Position;

            UserPreferences.Instance.OwnScreenKeyboard = true;
            OwnKeyboard.WorkingAreaForTests = new PixelRect(0, 0, width, height);
            dialog.Activate();
            amount.Focus();
            UiShot.Pump();
            OwnKeyboard.Show(amount);
            UiShot.Settle(10, 30);

            Frame(dialog, $"pay-{width}");
            var problems = new[] { Unreachable(dialog, pay, "«Оплатить»"), Unreachable(dialog, cancel, "«Отмена»"), Unreachable(dialog, amount, "«Получено»") }
                .Where(p => p is not null).ToList();
            problems.Should().BeEmpty($"оплата {width}x{height}: окно {dialog.Position} {dialog.Bounds.Size}, клавиатура {OwnKeyboard.Occupied}");

            var view = OwnKeyboard.KeyboardWindow!.View;
            void Tap(string key)
            {
                view.Tap(key);
                UiShot.Pump();
            }

            // щелчок по уже заполненной сумме и набор — значение заменяется, а не дописывается в середину
            amount.Text = "500";
            UiShot.Pump();
            UiDrive.Click(dialog, amount);
            UiShot.Settle(3, 20);
            Tap("2");
            amount.Text.Should().Be("2", "первый набор после выбора поля заменяет сумму");
            Tap("0");
            amount.Text.Should().Be("20", "дальше — обычный набор");

            // «▶» в конце суммы не переключает способ оплаты; «◀» и набор правят сумму
            amount.CaretIndex = amount.SelectionStart = amount.SelectionEnd = 2;
            Tap(OwnKeyboardLayout.Right);
            vm.IsCashMode.Should().BeTrue("стрелка своей клавиатуры только двигает курсор");
            Tap(OwnKeyboardLayout.Left);
            Tap("5");
            amount.Text.Should().Be("250");

            // выбрали поле и стёрли — это правка, значение не заменяется целиком
            UiDrive.Click(dialog, amount);
            amount.CaretIndex = amount.SelectionStart = amount.SelectionEnd = 3;
            Tap(OwnKeyboardLayout.Back);
            Tap("7");
            amount.Text.Should().Be("257");

            // физическая клавиатура — как раньше: стрелка вправо в конце суммы переключает способ
            amount.CaretIndex = amount.SelectionStart = amount.SelectionEnd = 3;
            dialog.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            dialog.KeyReleaseQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            UiShot.Settle(3, 20);
            vm.IsCashMode.Should().BeFalse("поведение физической клавиатуры не меняется");

            OwnKeyboard.Hide();
            UiShot.Settle(8, 30);
            dialog.Bounds.Size.Should().Be(sizeBefore, "клавиатуру спрятали — окно оплаты как было");
            dialog.Position.Should().Be(positionBefore);
        }
        finally
        {
            dialog?.Close();
            UiShot.Settle(4, 30);
            restore();
        }
    }

    /// <summary>Остальные окна с полем ввода и кнопками подтверждения — на самом маленьком из заявленных экранов.</summary>
    [AvaloniaTheory]
    [InlineData("open-shift")]
    [InlineData("close-shift")]
    [InlineData("pay-debt")]
    [InlineData("return-sale")]
    public async Task Dialogs_FooterButtonsStayAboveTheKeyboard(string screen)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        ModalShell.WorkingAreaForTests = new Size(1024, 728);
        var window = ScreenCatalog.Get(screen).Create();
        try
        {
            window.Show();
            UiShot.Settle(8, 30);
            window.Position = new PixelPoint(200, Math.Max(0, (728 - (int)window.Bounds.Height) / 2));
            UiShot.Settle(3, 30);
            var box = window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.IsEffectivelyVisible && !t.IsReadOnly && t.IsEffectivelyEnabled);
            if (box is null)
                return; // без поля ввода клавиатура не открывается
            var footer = window.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && (b.IsDefault || b.IsCancel || b.Classes.Contains("modal-primary"))).ToList();
            footer.Should().NotBeEmpty();
            var height = window.Bounds.Height;

            UserPreferences.Instance.OwnScreenKeyboard = true;
            OwnKeyboard.WorkingAreaForTests = new PixelRect(0, 0, 1024, 728);
            window.Activate();
            box.Focus();
            UiShot.Pump();
            OwnKeyboard.Show(box);
            UiShot.Settle(10, 30);

            footer.Select(b => Unreachable(window, b, "«" + (UiDrive.TextOf(b) ?? b.Name) + "»")).Where(p => p is not null).ToList()
                .Should().BeEmpty($"{screen}: окно {window.Position} {window.Bounds.Size}, клавиатура {OwnKeyboard.Occupied}");
            Unreachable(window, box, "поле").Should().BeNull();

            OwnKeyboard.Hide();
            UiShot.Settle(6, 30);
            window.Bounds.Height.Should().BeApproximately(height, 1);
        }
        finally
        {
            window.Close();
            UiShot.Settle(3, 20);
        }
    }
}
