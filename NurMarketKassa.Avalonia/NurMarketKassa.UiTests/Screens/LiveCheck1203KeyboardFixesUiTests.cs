using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-03 (замечания живой проверки 1.18.2): «Погасить одной суммой» открывала буквы и набор дописывался к «388,00»; в «В долг» → «Внесено сейчас»
/// Enter не проводил чек; «Оплата долга → История» была пуста сразу после погашения; своя клавиатура закрывала «Оприходовать» в приёмке.</summary>
[Collection("UiScenarios")]
public sealed class LiveCheck1203KeyboardFixesUiTests : IDisposable
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private readonly bool _saved = UserPreferences.Instance.OwnScreenKeyboard;
    private readonly bool _savedIsOwner = AppMode.IsOwner;

    public LiveCheck1203KeyboardFixesUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        UiFake.Server.Json("GET", "/api/main/clients/", 200, "{\"count\":0,\"next\":null,\"previous\":null,\"results\":[]}");
        UiFake.Server.Json("GET", "/api/main/clients/debtors/", 200, "[]");
    }

    public void Dispose()
    {
        OwnKeyboard.Close();
        OwnKeyboard.WorkingAreaForTests = null;
        UserPreferences.Instance.OwnScreenKeyboard = _saved;
        typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!.SetValue(null, _savedIsOwner);
        UiShot.Pump();
    }

    private static void Tap(params string[] keys)
    {
        foreach (var key in keys)
        {
            OwnKeyboard.KeyboardWindow!.View.Tap(key);
            UiShot.Pump();
        }
    }

    private static PayDebtDialog DebtWithClient()
    {
        var dialog = new PayDebtDialog();
        typeof(PayDebtDialog).GetProperty("SelectedClient", Hidden)!.SetValue(dialog, new ClientOption { Id = "c-1", DisplayName = "Асан · 099980" });
        dialog.DebtSales.Add(new DebtSaleRow
        {
            Id = "sale-1", DealId = "deal-1", Number = "1001", DateDisplay = "24.11.2026 13:55", FirstItemName = "Хлеб",
            Amount = 388, AmountDisplay = "388,00 сом", AmountToPayText = "388.00", SaleRemaining = 388, CreatedAt = new DateTimeOffset(2026, 11, 24, 13, 55, 0, TimeSpan.Zero),
        });
        return dialog;
    }

    [AvaloniaFact]
    public async Task DebtAmounts_OpenDigits_FirstTypingReplacesTheSum()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var dialog = DebtWithClient();
        try
        {
            dialog.Show();
            UiShot.Settle(6, 30);
            dialog.PayAllAmountText = "388,00";
            UiShot.Settle(4, 30);
            UserPreferences.Instance.OwnScreenKeyboard = true;
            var all = UiDrive.Find<TextBox>(dialog, "PayAllAmountBox");
            var row = dialog.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && t.Text == "388.00");
            foreach (var box in new[] { all, row })
            {
                dialog.Activate();
                box.Focus();
                UiShot.Pump();
                OwnKeyboard.Show(box);
                UiShot.Settle(4, 30);
                OwnKeyboard.KeyboardWindow!.View.CurrentPage.Should().Be(OwnKeyboardPage.Digits, "денежное поле — цифры");
                Tap("2", "6", "0");
                box.Text.Should().Be("260", "первый набор после выбора поля заменяет сумму, а не дописывается к ней");
                OwnKeyboard.Hide();
                UiShot.Settle(2, 20);
            }
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task OneRule_RecognisesNumbers_AndLeavesTextFieldsAlone()
    {
        await TestHost.WarmAsync();
        bool Digits(TextBox box) => NumericFocus.IsDigitsInput(box);
        Digits(new TextBox { Text = "388,00" }).Should().BeTrue("в поле сумма");
        Digits(new TextBox { Text = "1 250,5" }).Should().BeTrue();
        Digits(new TextBox { Watermark = "9100" }).Should().BeTrue("подсказка — число");
        Digits(new TextBox { HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Right }).Should().BeTrue("суммы выровнены по правому краю");
        var marked = new TextBox();
        marked.Classes.Add(NumericFocus.DigitsClass);
        Digits(marked).Should().BeTrue();
        Digits(new TextBox()).Should().BeFalse();
        Digits(new TextBox { Text = "Молоко 3,2%", Watermark = "Название" }).Should().BeFalse();
        Digits(new TextBox { Watermark = "192.168.0.50" }).Should().BeFalse();
        Digits(new TextBox { Watermark = "+996 700 000000" }).Should().BeFalse();
        Digits(new TextBox { Text = "388,00", AcceptsReturn = true }).Should().BeFalse("многострочное поле — буквы");
    }

    private static string AppDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "NurMarketKassa.Avalonia", "App.axaml")))
                return Path.Combine(dir.FullName, "NurMarketKassa.Avalonia");
        throw new InvalidOperationException("Не найдена папка проекта приложения (App.axaml).");
    }

    /// <summary>Сторож общего правила: поле в разметке, по имени или привязке денежное или числовое, обязано иметь признак числа (иначе своя клавиатура откроет буквы).</summary>
    // 2026-12-04: [AvaloniaFact] — Dispose класса прокачивает диспетчер; с обычным [Fact] после других тестов падал «Call from invalid thread».
    [AvaloniaFact]
    public void Markup_EveryMoneyOrNumberField_HasANumberSign()
    {
        var element = new Regex("<TextBox(?=[\\s/>])(?:[^<>\"]|\"[^\"]*\")*?/?>", RegexOptions.Singleline);
        var name = new Regex("(?:x:Name|Name)=\"([^\"]*)\"|\\sText=\"\\{(?:Reflection)?Binding\\s+([\\w.]+)");
        var numeric = new Regex("Amount|Price|Quantity|Qty|Percent|Cash|Cost|Markup|Penalty|Baud|Months|Discount|Weight|Points|Margin");
        var text = new Regex("Search|Barcode|Reason|Comment|Name(?!Box)|Watermark");
        var sign = new Regex("Classes=\"[^\"]*\\b(numField|numZero|num|pay-amount|digits)\\b|HorizontalContentAlignment=\"Right\"|\\sTextAlignment=\"Right\""
                             + "|Watermark=\"\\d[\\d ]*([.,]\\d+)?%?\"|\\sText=\"\\d+[.,]\\d+\"|IsReadOnly=\"True\"");
        var problems = new List<string>();
        var checkedFields = 0;
        foreach (var path in Directory.EnumerateFiles(AppDir(), "*.axaml", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;
            var source = File.ReadAllText(path);
            foreach (Match box in element.Matches(source))
            {
                var names = string.Join(" ", name.Matches(box.Value).Select(m => m.Groups[1].Value + m.Groups[2].Value));
                if (!numeric.IsMatch(names) || text.IsMatch(names))
                    continue;
                checkedFields++;
                if (!sign.IsMatch(box.Value))
                    problems.Add($"{Path.GetFileName(path)}:{source[..box.Index].Count(c => c == '\n') + 1} {names}");
            }
        }
        checkedFields.Should().BeGreaterThan(30);
        problems.Should().BeEmpty("числовому полю нужен класс «digits» (или numField) — см. NumericFocus.IsDigitsInput");
    }

    private sealed class Display : ICustomerDisplayService
    {
        public void Show() { }
        public void Hide() { }
        public void UpdateCart(CustomerDisplayCartSnapshot snapshot) { }
        public void SetPaymentStatus(CustomerDisplayPaymentStatus status, string? message = null) { }
        public void SetSelectedBankQrPath(string? qrPath) { }
        public bool ShowsPaymentQrToCustomer => false;
    }

    private static async Task<(Window Owner, CheckoutDialog Dialog, CheckoutViewModel Vm, List<bool> Closes, TextBox Paid)> DebtSaleAsync(string paid)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var vm = new CheckoutViewModel(new CartTotalsCalculator.CartTotals { Subtotal = 1000, TotalDue = 1000, LineCount = 1 }, "", "", null, new Display()) { IsPrintReceiptEnabled = false };
        var owner = new Window { Width = 1366, Height = 768 };
        owner.Show();
        UiShot.Settle(2);
        var dialog = new CheckoutDialog(vm, TestHost.Services.GetRequiredService<IDialogService>());
        dialog.DockTo(owner);
        var closes = new List<bool>();
        vm.RequestClose += result => closes.Add(result);
        _ = dialog.ShowDialog<bool?>(owner);
        UiShot.Settle(3);
        vm.PreselectClient(new ClientOption { Id = "c1", DisplayName = "Асан · +996555000111", Name = "Асан", Phone = "+996555000111" });
        vm.IsDebt = true;
        vm.DebtCashReceived = paid;
        UiShot.Settle(8);
        var box = UiDrive.Find<TextBox>(dialog, "DebtPaidBox");
        dialog.Activate();
        box.Focus();
        UiShot.Pump();
        return (owner, dialog, vm, closes, box);
    }

    private static void CloseAll(Window owner, Window dialog)
    {
        OwnKeyboard.Close();
        dialog.Close();
        owner.Close();
        UiShot.Pump();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DebtPaidNow_EnterPaysOnce(bool ownKeyboard)
    {
        var (owner, dialog, _, closes, box) = await DebtSaleAsync("300");
        try
        {
            if (ownKeyboard)
            {
                UserPreferences.Instance.OwnScreenKeyboard = true;
                OwnKeyboard.Show(box);
                UiShot.Settle(4, 30);
                Tap(OwnKeyboardLayout.Enter);
            }
            else
            {
                dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                UiShot.Pump();
            }
            UiShot.Settle(4, 30);
            closes.Should().Equal(new[] { true }, "Enter в «Внесено сейчас» = «Оплатить», один раз");
        }
        finally
        {
            CloseAll(owner, dialog);
        }
    }

    [AvaloniaFact]
    public async Task DebtPaidNow_HeldEnterDoesNotRepeat()
    {
        // внесено больше суммы чека — «Оплатить» отвечает ошибкой, окно остаётся: видно, сколько раз сработал Enter
        var (owner, dialog, vm, closes, _) = await DebtSaleAsync("5000");
        try
        {
            vm.ErrorMessage = "";
            dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            UiShot.Pump();
            vm.ErrorMessage.Should().NotBeNullOrEmpty("Enter проверил оплату теми же правилами, что кнопка");
            vm.ErrorMessage = "";
            dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None); // автоповтор удерживаемой клавиши
            UiShot.Pump();
            vm.ErrorMessage.Should().BeNullOrEmpty("удерживаемый Enter второй раз не проводит");
            dialog.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            UiShot.Pump();
            vm.ErrorMessage.Should().NotBeNullOrEmpty("новое нажатие — новая попытка");
            closes.Should().BeEmpty();
        }
        finally
        {
            CloseAll(owner, dialog);
        }
    }

    private static void Sales(string? status, string results)
    {
        var request = Request.Create().WithPath("/api/main/pos/sales/").UsingGet();
        if (status is not null)
            request = request.WithParam("status", status);
        UiFake.Server.Server.Given(request).AtPriority(status is null ? 20 : 10)
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json").WithBody("{\"count\":0,\"next\":null,\"results\":[" + results + "]}"));
    }

    [AvaloniaFact]
    public async Task DebtHistory_ShowsPaidOffDebtReceipts()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        Sales("debt", "");
        Sales("partially_returned", "");
        // покупки клиента без фильтра статуса: погашенный долг (сервер перевёл в paid), обычная продажа и отменённый долг
        Sales(null,
            "{\"id\":\"paid-debt\",\"status\":\"paid\",\"payment_method\":\"debt\",\"total\":\"260.00\",\"debt_amount\":\"0.00\",\"created_at\":\"2026-12-03T10:00:00+06:00\",\"first_item_name\":\"Хлеб\"},"
            + "{\"id\":\"cash\",\"status\":\"paid\",\"payment_method\":\"cash\",\"total\":\"90.00\",\"created_at\":\"2026-12-03T09:00:00+06:00\",\"first_item_name\":\"Молоко\"},"
            + "{\"id\":\"canceled\",\"status\":\"canceled\",\"payment_method\":\"debt\",\"total\":\"50.00\",\"created_at\":\"2026-12-02T09:00:00+06:00\",\"first_item_name\":\"Соль\"}");
        UiFake.Server.Json("GET", "/api/main/clients/c-1/deals/", 200, "{\"count\":0,\"next\":null,\"results\":[]}");
        var dialog = new PayDebtDialog();
        try
        {
            dialog.Show();
            UiShot.Settle(4, 30);
            typeof(PayDebtDialog).GetProperty("SelectedClient", Hidden)!.SetValue(dialog, new ClientOption { Id = "c-1", DisplayName = "Асан" });
            var load = (Task<bool>)typeof(PayDebtDialog).GetMethod("LoadDebtSalesAsync", Hidden)!.Invoke(dialog, ["c-1", false])!;
            UiRobot.WaitFor(() => load.IsCompleted, 15000).Should().BeTrue();
            dialog.DebtSales.Should().BeEmpty();

            typeof(PayDebtDialog).GetMethod("ShowHistoryTab_Click", Hidden)!.Invoke(dialog, [null, new Avalonia.Interactivity.RoutedEventArgs()]);
            UiRobot.WaitFor(() => dialog.DebtHistory.Count > 0, 15000).Should().BeTrue("погашенный долг виден в «Истории»");
            UiShot.Settle(4, 30);
            dialog.DebtHistory.Select(r => r.Id).Should().Equal("paid-debt");
            dialog.DebtHistory[0].OriginalAmountDisplay.Should().Contain("260,00");
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
        }
    }

    /// <summary>Рабочие области 1920×1080, 1366×768 и 1024×768 (минус панель задач); программа владельца и «Склад» самой кассы (окно на весь экран).</summary>
    public static IEnumerable<object[]> Areas() =>
        from owner in new[] { true, false }
        from area in new[] { (1920, 1032), (1366, 728), (1024, 728) }
        select new object[] { area.Item1, area.Item2, owner };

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
        foreach (var point in new[] { new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), new Point(control.Bounds.Width / 2, control.Bounds.Height - 3) })
        {
            var at = control.TranslatePoint(point, window)!.Value;
            if (window.GetVisualAt(at) is not { } hit || !hit.GetSelfAndVisualAncestors().Contains(control))
                return $"{what}: в точке {at} не он ({window.GetVisualAt(at)?.GetType().Name ?? "пусто"})";
        }
        return null;
    }

    /// <summary>«Склад → Приёмка»: клавиатура открыта в поле скана, в количестве и в цене строки — «Оприходовать» и само поле видны и нажимаются.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Areas))]
    public async Task Receiving_CommitStaysAboveTheKeyboard(int width, int height, bool owner)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!.SetValue(null, owner);
        Window shell = owner ? new OwnerShellWindow { Width = width, Height = height } : TestHost.Services.GetRequiredService<WarehouseWindow>();
        var section = owner ? null : (WarehouseWindow)shell;
        try
        {
            shell.Show();
            UiShot.Settle(4, 30);
            for (var attempt = 0; owner && attempt < 5; attempt++)
            {
                shell.WindowState = WindowState.Normal;
                shell.Width = width;
                shell.Height = height;
                shell.Position = default;
                UiShot.Settle(4, 40);
            }
            if (owner)
            {
                var open = shell.GetType().GetMethod("OpenSection", Hidden, null, [typeof(string), typeof(Func<Window>)], null)!;
                open.Invoke(shell, ["warehouse", (Func<Window>)(() => section = TestHost.Services.GetRequiredService<WarehouseWindow>())]);
            }
            else
            {
                shell.WindowState = WindowState.Maximized; // «Склад» в кассе открыт на весь экран
                shell.Width = width;
                shell.Height = height;
                shell.Position = default;
            }
            UiShot.Settle(10, 40);
            UiDrive.Find<TabControl>(section!, "WarehouseTabs").SelectedItem = UiDrive.Find<TabItem>(section!, "ReceivingTabItem");
            UiShot.Settle(10, 40);
            var vm = (WarehouseViewModel)section!.DataContext!;
            vm.ReceivingLines.Clear();
            var commit = UiDrive.Find<Button>(section, "ReceivingCommitButton");
            // раздел программы владельца — отдельное окно поверх оболочки: поля приёмки и «Оприходовать» принадлежат ему
            TextBox Scan() => section!.GetVisualDescendants().OfType<TextBox>()
                .First(t => t.IsEffectivelyVisible && !t.IsReadOnly && t.Watermark is { } w && w.Contains("штрихкод", StringComparison.OrdinalIgnoreCase));
            var problems = new List<string>();

            void Check(TextBox box, string state)
            {
                shell.Activate();
                box.Focus();
                UiShot.Pump();
                var attached = TopLevel.GetTopLevel(box) is not null;
                OwnKeyboard.Show(box);
                var shownAtOnce = OwnKeyboard.IsShown;
                var attachedAtOnce = TopLevel.GetTopLevel(box) is not null;
                UiShot.Settle(14, 40);
                if (!OwnKeyboard.IsShown)
                    throw new Xunit.Sdk.XunitException($"{state}: клавиатура не держится; поле на экране после фокуса={attached}, сразу после Show: показана={shownAtOnce} поле={attachedAtOnce}, поля окна {section!.Padding}; прежние замечания: {string.Join(" | ", problems)}");
                OwnKeyboard.IsShown.Should().BeTrue($"{state}: клавиатура открылась (поле {box.Name} видно: {box.IsEffectivelyVisible}, окно {TopLevel.GetTopLevel(box)?.GetType().Name})");
                if (Environment.GetEnvironmentVariable("NURMARKET_KB_SHOTS") is { Length: > 0 } folder)
                {
                    using var bitmap = section!.CaptureRenderedFrame();
                    bitmap?.Save(Path.Combine(folder, $"receiving-{(owner ? "own" : "kassa")}-{width}-{problems.Count}-{state.GetHashCode():x}.png"));
                }
                if (Unreachable(section!, commit, $"{state}: «Оприходовать»") is { } p)
                    problems.Add(p + $", окно раздела {section!.ClientSize}, поля {section.Padding}");
                if (Unreachable(section!, box, $"{state}: поле") is { } f)
                    problems.Add(f);
                OwnKeyboard.Hide();
                UiShot.Settle(6, 40);
            }

            UserPreferences.Instance.OwnScreenKeyboard = true;
            OwnKeyboard.WorkingAreaForTests = new PixelRect(0, 0, width, height);
            Check(Scan(), "пустая приёмка");
            for (var i = 0; i < 3; i++)
            {
                vm.ReceivingLines.Add(new ReceivingLineVm { Barcode = "46000000010" + i, ProductName = "Товар " + i, Source = ReceivingSource.Unknown, Quantity = 1 + i, PurchasePrice = 10, SalePrice = 15 });
                UiShot.Settle(6, 40);
            }
            Check(Scan(), "три строки");
            foreach (var tag in new[] { "qty", "sale" })
            {
                // как человек: строка прокручена на экран, потом касание поля
                var line = vm.ReceivingLines[^1];
                RcvCards.FieldOrNull(section, line, tag)!.BringIntoView();
                UiShot.Settle(8, 40);
                var cell = RcvCards.FieldOrNull(section, line, tag)!;
                var state = tag == "qty" ? "количество" : "цена продажи";
                TopLevel.GetTopLevel(cell).Should().NotBeNull(state + ": поле на экране до касания");
                Check(cell, state);
            }
            problems.Should().BeEmpty($"приёмка {width}x{height}");
            section!.Padding.Bottom.Should().Be(0, "клавиатуру спрятали — поля окна вернулись");
            UiDrive.Find<Border>(section, "WindowHeaderBorder").IsVisible.Should().BeTrue("спрятанные под клавиатуру ряды вернулись");
            UiDrive.Find<StackPanel>(section, "ReceivingSupplierBlock").IsVisible.Should().BeTrue("«Поставщик» вернулся");
        }
        finally
        {
            if (section?.DataContext is WarehouseViewModel model)
                model.ReceivingLines.Clear();
            OwnKeyboard.Close();
            if (owner)
                section?.Close();
            shell.Close();
            UiShot.Pump();
        }
    }
}
