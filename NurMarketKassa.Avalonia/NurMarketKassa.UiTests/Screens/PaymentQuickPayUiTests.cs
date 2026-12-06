using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels;
using NurMarketKassa.Ui.Shared;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-05 (идея из инструкции UMAG, одобрил владелец): окно оплаты — «+50 … +1000» и «Сброс» под «Получено», банк в одно касание.
/// Клавиши и сканер не меняются: Enter — «Оплатить», скан не нажимает новые кнопки, курсор из поля суммы не уходит. 1024×600 и 1366×768, ru/ky/uz.
/// Снимки для глаз (не эталоны): %TEMP%\nurmarket-tests\ui-actual\quickpay-*.png.</summary>
[Collection("UiScenarios")]
public sealed class PaymentQuickPayUiTests
{
    private sealed class Display : ICustomerDisplayService
    {
        public void Show() { }
        public void Hide() { }
        public void UpdateCart(CustomerDisplayCartSnapshot snapshot) { }
        public void SetPaymentStatus(CustomerDisplayPaymentStatus status, string? message = null) { }
        public void SetSelectedBankQrPath(string? qrPath) { }
        public bool ShowsPaymentQrToCustomer => false;
    }

    private sealed class Rig : IDisposable
    {
        private readonly bool _card = UserPreferences.Instance.CheckoutCardPay;
        private readonly List<string>? _banks = UserPreferences.Instance.VisibleBankNames;
        private readonly string? _accent = UserPreferences.Instance.AccentTheme;
        public Window Owner = null!;
        public CheckoutDialog Dialog = null!;
        public CheckoutViewModel Vm = null!;
        public readonly List<bool> Closes = new();

        public static Task<Rig> OpenAsync(int width = 1366, int height = 768, AppLanguage lang = AppLanguage.Russian,
            UiTheme theme = UiTheme.Light, params string[] banks) => OpenWithTotalAsync(1234.56, width, height, lang, theme, banks);

        public static async Task<Rig> OpenWithTotalAsync(double total, int width, int height, AppLanguage lang, UiTheme theme, params string[] banks)
        {
            await TestHost.WarmAsync();
            UiShot.Setup(theme, lang);
            var rig = new Rig();
            // «Сенсорная» тема в кассе включает цифровой блок под суммами (ShowKeypad) — проверяем раскладку вместе с ним.
            UserPreferences.Instance.AccentTheme = theme == UiTheme.Touch ? "touch" : "classic";
            UserPreferences.Instance.CheckoutCardPay = false;
            UserPreferences.Instance.VisibleBankNames = banks.Length > 0 ? banks.ToList() : new List<string> { "MBank", "Элкарт", "ФинкаБанк" };
            rig.Vm = new CheckoutViewModel(new CartTotalsCalculator.CartTotals { Subtotal = total, TotalDue = total, LineCount = 3 }, "", "", null, new Display())
            { IsPrintReceiptEnabled = false };
            rig.Owner = new Window { Width = width, Height = height };
            rig.Owner.Show();
            UiShot.Settle(2);
            rig.Dialog = new CheckoutDialog(rig.Vm, TestHost.Services.GetRequiredService<IDialogService>());
            rig.Dialog.DockTo(rig.Owner);
            rig.Vm.RequestClose += rig.Closes.Add;
            _ = rig.Dialog.ShowDialog<bool?>(rig.Owner);
            rig.Dialog.Activate();
            UiShot.Settle(6);
            return rig;
        }

        public TextBox Cash => UiDrive.Find<TextBox>(Dialog, "CashReceivedBox");
        public object? Focused => Dialog.FocusManager?.GetFocusedElement();

        /// <summary>Видимые «+»: рядом под суммами, а при цифровом блоке — сбоку от него.</summary>
        public List<Button> AddButtons => Dialog.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("pay-add") && b.IsEffectivelyVisible).ToList();
        public Button Plus(string tag) => AddButtons.Single(b => (string?)b.Tag == tag);
        public List<Button> BankButtons => Dialog.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("pay-bank")).ToList();

        public void Tap(Button b)
        {
            UiDrive.Click(Dialog, b);
            UiShot.Settle(2, 15);
        }

        public void Key_(PhysicalKey key)
        {
            Dialog.KeyPressQwerty(key, RawInputModifiers.None);
            UiShot.Pump();
            if (!Dialog.IsVisible)
                return; // Enter провёл оплату — окно закрыто
            Dialog.KeyReleaseQwerty(key, RawInputModifiers.None);
            UiShot.Pump();
        }

        /// <summary>Сканер: цифры по 8 мс друг за другом и сразу Enter.</summary>
        public void Scan(VirtualKeyClock clock, string code)
        {
            clock.Tick(1000);
            foreach (var ch in code)
            {
                clock.Tick();
                var key = PhysicalKey.Digit0 + (ch - '0');
                Dialog.KeyPressQwerty(key, RawInputModifiers.None);
                Dialog.KeyTextInput(ch.ToString());
                Dialog.KeyReleaseQwerty(key, RawInputModifiers.None);
                UiShot.Pump();
            }
            clock.Tick();
            Key_(PhysicalKey.Enter);
            UiShot.Settle(3, 20);
        }

        public void Save(string name)
        {
            using var shot = UiShot.Render(Dialog);
            using var image = SKImage.FromBitmap(shot);
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"quickpay-{name}.png"), data.ToArray());
        }

        public void Dispose()
        {
            Dialog.Close();
            Owner.Close();
            UiShot.Pump();
            UserPreferences.Instance.CheckoutCardPay = _card;
            UserPreferences.Instance.VisibleBankNames = _banks!;
            UserPreferences.Instance.AccentTheme = _accent!;
        }
    }

    /// <summary>2026-12-05: в одной колонке (окно 400) «Отмена» резалась до «Отме…» («Сенсорная», ru). Подпись видна целиком, без многоточия и разрыва слова;
    /// «Оплатить» остаётся шире «Отмены». TextClipChecker надписи с многоточием пропускает — поэтому отдельная проверка.</summary>
    [AvaloniaTheory]
    [InlineData(900, 700, AppLanguage.Russian, UiTheme.Touch)]
    [InlineData(900, 700, AppLanguage.Russian, UiTheme.Light)]
    [InlineData(900, 700, AppLanguage.Kyrgyz, UiTheme.Touch)]
    [InlineData(900, 700, AppLanguage.Uzbek, UiTheme.Touch)]
    [InlineData(1366, 768, AppLanguage.Russian, UiTheme.Touch)]
    public async Task Footer_CancelLabel_IsNotCut(int width, int height, AppLanguage lang, UiTheme theme)
    {
        using var rig = await Rig.OpenAsync(width, height, lang, theme);
        var cancel = rig.Dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("foot-cancel"));
        var pay = UiDrive.Find<Button>(rig.Dialog, "PayButton");
        var label = cancel.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text != "Esc");
        rig.Save($"footer-{width}x{height}-{lang}-{theme}");
        var lines = label.TextLayout.TextLines;
        var info = $"{width}x{height} {lang} {theme}: окно {rig.Dialog.Bounds.Width:0}, «Отмена» {cancel.Bounds.Width:0}, подпись {label.Bounds.Width:0}, «{label.Text}», строк {lines.Count}";
        lines.Should().NotContain(l => l.HasCollapsed, $"без многоточия — {info}");
        lines.Count.Should().BeLessThanOrEqualTo(label.Text!.Split(' ').Length, $"слово не разорвано — {info}");
        pay.Bounds.Width.Should().BeGreaterThan(cancel.Bounds.Width, info);
    }

    /// <summary>2026-12-05 (живая проверка): при итоге 78,00 на «Ровно 78,00» было видно только «Ровно» — подпись переносилась на вторую строку, а кнопка
    /// показывала одну. Сумма видна целиком при любом значении, на любом языке и в тесной раскладке (одна колонка, цифровой блок).</summary>
    [AvaloniaTheory]
    [InlineData(1366, 768, AppLanguage.Russian, UiTheme.Light)]
    [InlineData(1366, 768, AppLanguage.Russian, UiTheme.Touch)]
    [InlineData(1024, 600, AppLanguage.Kyrgyz, UiTheme.Touch)]
    [InlineData(1024, 600, AppLanguage.Uzbek, UiTheme.Light)]
    [InlineData(1280, 720, AppLanguage.English, UiTheme.Dark)]
    [InlineData(900, 700, AppLanguage.Turkish, UiTheme.Touch)]
    [InlineData(900, 700, AppLanguage.Russian, UiTheme.Light)]
    public async Task ExactButton_AmountIsNeverCut(int width, int height, AppLanguage lang, UiTheme theme)
    {
        foreach (var total in new[] { 7.0, 78.0, 106.0, 888.88, 1234.56, 77777.77, 1234567.89, 99999999.99 })
        {
            using var rig = await Rig.OpenWithTotalAsync(total, width, height, lang, theme);
            var button = rig.Dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("exact"));
            button.BringIntoView();
            UiShot.Settle(4);
            var texts = button.GetVisualDescendants().OfType<TextBlock>().ToList();
            var label = string.Join(" ", texts.Select(t => t.Text));
            label.Should().Be(rig.Vm.ExactCashLabel);
            label.Should().EndWith(MoneyText.Amount(total));
            var places = new List<Rect>();
            foreach (var text in texts)
            {
                var lines = text.TextLayout.TextLines;
                var shown = new Rect(text.Bounds.Size).TransformToAABB(text.TransformToVisual(button)!.Value);
                var info = $"{total} {width}x{height} {lang} {theme}: кнопка {button.Bounds.Width:0.##}x{button.Bounds.Height:0}, «{text.Text}» {text.Bounds.Width:0.##}x{text.Bounds.Height:0}, на экране {shown.Width:0.##}x{shown.Height:0.##}, строк {lines.Count}";
                lines.Should().NotContain(l => l.HasCollapsed, info);
                lines.Count.Should().Be(1, $"без переносов — вторая строка в кнопке не видна; {info}");
                lines[0].WidthIncludingTrailingWhitespace.Should().BeLessThanOrEqualTo(text.Bounds.Width + 0.5, info);
                shown.Left.Should().BeGreaterThanOrEqualTo(-0.5, info);
                shown.Right.Should().BeLessThanOrEqualTo(button.Bounds.Width + 0.5, info);
                shown.Top.Should().BeGreaterThanOrEqualTo(-0.5, info);
                shown.Bottom.Should().BeLessThanOrEqualTo(button.Bounds.Height + 0.5, info);
                if (total <= 77777.77)
                    (shown.Height / text.Bounds.Height).Should().BeGreaterThan(0.75, $"обычные суммы читаются без сильного уменьшения; {info}");
                places.Add(shown);
            }
            places[0].Intersect(places[1]).Should().Match<Rect>(r => r.Width < 0.5 || r.Height < 0.5, "слово и сумма не налезают");
        }
    }

    [AvaloniaFact]
    public async Task PlusButtons_BuildAmountFromBills_FocusStays_EnterPays()
    {
        using var rig = await Rig.OpenAsync();
        rig.Focused.Should().BeSameAs(rig.Cash);

        rig.Tap(rig.Plus("1000"));
        rig.Cash.Text.Should().Be("1000,00", "первое «+» заменяет подставленный итог");
        rig.Tap(rig.Plus("200"));
        rig.Tap(rig.Plus("200"));

        rig.Cash.Text.Should().Be("1400,00");
        rig.Vm.CashReceivedForApi.Should().Be("1400.00");
        rig.Focused.Should().BeSameAs(rig.Cash, "курсор остаётся в «Получено»");
        rig.Closes.Should().BeEmpty("кнопки суммы оплату не проводят");

        rig.Key_(PhysicalKey.Enter);
        rig.Closes.Should().Equal(new[] { true }, "Enter — «Оплатить», а не повтор «+200»");
        rig.Cash.Text.Should().Be("1400,00");
    }

    [AvaloniaFact]
    public async Task Clear_ThenTypeOrAdd_AndTypingAfterPlusReplacesSum()
    {
        using var rig = await Rig.OpenAsync();
        rig.Tap(rig.Plus("500"));
        rig.Tap(rig.Plus("clear"));
        rig.Cash.Text.Should().BeNullOrEmpty();
        rig.Vm.CanPay.Should().BeFalse();
        rig.Focused.Should().BeSameAs(rig.Cash);

        rig.Tap(rig.Plus("100"));
        rig.Cash.Text.Should().Be("100,00");

        rig.Dialog.KeyTextInput("2000"); // сумма выделена, как при открытии окна
        UiShot.Pump();
        rig.Cash.Text.Should().Be("2000");
        rig.Tap(rig.Plus("50"));
        rig.Cash.Text.Should().Be("2050,00", "набранное с клавиатуры «+» продолжает");
    }

    [AvaloniaFact]
    public async Task Scanner_DoesNotPressNewButtons_AndDoesNotSpoilAutoMark()
    {
        using var clock = new VirtualKeyClock();
        using var rig = await Rig.OpenAsync();

        rig.Scan(clock, "4700001");
        rig.Closes.Should().BeEmpty("скан оплату не проводит");
        rig.Cash.Text.Should().Be("1234,56");
        rig.Tap(rig.Plus("200"));
        rig.Cash.Text.Should().Be("200,00", "после скана итог по-прежнему считается подставленным кассой");

        clock.Tick(2000);
        rig.Scan(clock, "4700002");
        rig.Cash.Text.Should().Be("200,00", "скан не нажал «+» и не изменил набранное");
        rig.Tap(rig.Plus("200"));
        rig.Cash.Text.Should().Be("400,00");
        rig.AddButtons.Should().OnlyContain(b => !b.Focusable && !b.IsDefault);
    }

    [AvaloniaFact]
    public async Task Banks_Few_AreButtons_OneTap_MixedFocusStays()
    {
        using var rig = await Rig.OpenAsync();
        rig.Vm.IsMixed = true;
        UiShot.Settle(6);
        var mixed = UiDrive.Find<TextBox>(rig.Dialog, "MixedCashBox");
        mixed.Focus();
        UiShot.Pump();

        UiDrive.Find<ComboBox>(rig.Dialog, "BankComboBox").IsEffectivelyVisible.Should().BeFalse("три банка — кнопками");
        rig.BankButtons.Should().HaveCount(3);
        rig.BankButtons.Count(b => b.Classes.Contains("selected")).Should().Be(1);
        var first = rig.Vm.SelectedBank;
        first.Should().BeSameAs(rig.Vm.Banks[0], "банк по умолчанию — как раньше");

        var second = rig.BankButtons[1];
        second.BringIntoView();
        UiShot.Settle(3);
        rig.Tap(second);

        rig.Vm.SelectedBank.Should().BeSameAs(rig.Vm.Banks[1]);
        second.Classes.Should().Contain("selected");
        rig.Focused.Should().BeSameAs(mixed, "касание банка не уводит курсор из поля суммы");
        rig.Closes.Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task Banks_Buttons_KeyboardAsInDropDown()
    {
        using var rig = await Rig.OpenAsync();
        rig.Vm.IsTransfer = true;
        UiShot.Settle(6);
        var option = UiDrive.Find<RadioButton>(rig.Dialog, "PayTransferOption");
        option.Focus(NavigationMethod.Directional);
        UiShot.Pump();
        var keys = UiDrive.Find<ContentControl>(rig.Dialog, "BankKeys");
        for (var i = 0; i < 12 && !ReferenceEquals(rig.Focused, keys); i++)
            rig.Key_(PhysicalKey.Tab);
        rig.Focused.Should().BeSameAs(keys, "до выбора банка доходят клавишей Tab, как до списка");
        rig.Save("bank-focus-1366x768-ru");

        rig.Key_(PhysicalKey.ArrowDown);
        rig.Vm.SelectedBank.Should().BeSameAs(rig.Vm.Banks[1]);
        rig.Key_(PhysicalKey.ArrowUp);
        rig.Vm.SelectedBank.Should().BeSameAs(rig.Vm.Banks[0]);
        rig.Vm.IsTransfer.Should().BeTrue("↑/↓ на банках способ оплаты не листают");

        rig.Key_(PhysicalKey.ArrowRight);
        rig.Vm.IsDebt.Should().BeTrue("←/→ — способ оплаты, как со списка банков");

        rig.Key_(PhysicalKey.ArrowLeft);
        rig.Vm.IsTransfer.Should().BeTrue();
        UiShot.Settle(3);
        keys.Focus(NavigationMethod.Tab);
        UiShot.Pump();
        rig.Key_(PhysicalKey.Enter);
        rig.Closes.Should().Equal(new[] { true }, "Enter — «Оплатить»");
    }

    [AvaloniaFact]
    public async Task Banks_One_NoPicker_Many_DropDown()
    {
        using (var one = await Rig.OpenAsync(banks: "MBank"))
        {
            one.Vm.IsTransfer = true;
            UiShot.Settle(6);
            one.Vm.SelectedBank!.BankName.Should().Be("MBank");
            UiDrive.Find<ComboBox>(one.Dialog, "BankComboBox").IsEffectivelyVisible.Should().BeFalse();
            one.BankButtons.Where(b => b.IsEffectivelyVisible).Should().BeEmpty();
            one.Vm.CanPay.Should().BeTrue();
        }

        using var many = await Rig.OpenAsync(banks: new[] { "MBank", "Элкарт", "ФинкаБанк", "Оптима Банк", "Демир Банк" });
        many.Vm.IsTransfer = true;
        UiShot.Settle(6);
        UiDrive.Find<ComboBox>(many.Dialog, "BankComboBox").IsEffectivelyVisible.Should().BeTrue("банков много — список");
        many.BankButtons.Where(b => b.IsEffectivelyVisible).Should().BeEmpty();
    }

    public static IEnumerable<object[]> Layouts() =>
        new (int W, int H, AppLanguage L, UiTheme T)[]
        {
            (1024, 600, AppLanguage.Russian, UiTheme.Light), (1024, 600, AppLanguage.Kyrgyz, UiTheme.Touch), (1024, 600, AppLanguage.Uzbek, UiTheme.Dark),
            (1366, 768, AppLanguage.Russian, UiTheme.Light), (1366, 768, AppLanguage.Kyrgyz, UiTheme.Dark), (1366, 768, AppLanguage.Uzbek, UiTheme.Touch),
            (900, 700, AppLanguage.Uzbek, UiTheme.Light), // одна колонка (окно 400): «+» в один ряд, банки по два
            (900, 700, AppLanguage.Russian, UiTheme.Touch), // одна колонка с цифровым блоком: «+» сбоку
        }.Select(c => new object[] { c.W, c.H, c.L, c.T });

    [AvaloniaTheory]
    [MemberData(nameof(Layouts))]
    public async Task Layout_PlusRowAndBankButtons_Fit_NoOverlap_Targets44(int width, int height, AppLanguage lang, UiTheme theme)
    {
        using var rig = await Rig.OpenAsync(width, height, lang, theme, "Элдик Банк", "Евразийский Банк", "Банк Компаньон", "Дос-Кредобанк");
        var tag = $"{width}x{height} {lang} {theme}";
        var code = lang == AppLanguage.Kyrgyz ? "ky" : lang == AppLanguage.Uzbek ? "uz" : "ru";
        var shot = $"{width}x{height}-{code}-{theme}";
        var scroll = UiDrive.Find<ScrollViewer>(rig.Dialog, "ContentScroll");
        Rect In(Control c) => new Rect(c.Bounds.Size).TransformToAABB(c.TransformToVisual(scroll)!.Value);

        void Check(string scope, IReadOnlyList<Button> buttons)
        {
            foreach (var b in buttons)
            {
                var r = In(b);
                r.Height.Should().BeGreaterThanOrEqualTo(43.5, $"цель касания по высоте {scope} {tag}");
                r.Width.Should().BeGreaterThanOrEqualTo(43.5, $"цель касания по ширине {scope} {tag}");
                r.Left.Should().BeGreaterThanOrEqualTo(-0.5, $"{scope} не за левым краем {tag}");
                r.Right.Should().BeLessThanOrEqualTo(scroll.Bounds.Width + 0.5, $"{scope} не за правым краем {tag}");
                r.Top.Should().BeGreaterThanOrEqualTo(-0.5, $"{scope} виден без прокрутки сверху {tag}");
                r.Bottom.Should().BeLessThanOrEqualTo(scroll.Viewport.Height + 0.5, $"{scope} виден без прокрутки {tag}: {r.Bottom:0} > {scroll.Viewport.Height:0}");
            }
            for (var i = 0; i < buttons.Count; i++)
            for (var j = i + 1; j < buttons.Count; j++)
            {
                var inter = In(buttons[i]).Intersect(In(buttons[j]));
                (inter.Width > 0.5 && inter.Height > 0.5).Should().BeFalse($"кнопки {i} и {j} не налезают ({scope} {tag})");
            }
            FormFieldsOverlapUiTests.FindViolations(rig.Dialog, scope).Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{tag}: поля и подписи не налезают");
            OverlapProbe.Find(rig.Dialog).Should().BeEmpty($"{tag}: ничего не перекрывается ({scope})");
            TextClipChecker.Find(rig.Dialog, scope, code).Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{tag}: текст не обрезан ({scope})");
        }

        // Одна колонка (главное окно уже 1000) и раньше прокручивалась (нижний ряд готовых сумм был за краем) — там сначала прокручиваем к ряду.
        var oneColumn = width < 1000;
        if (oneColumn)
        {
            if (theme == UiTheme.Touch)
                UiDrive.Find<Avalonia.Controls.Primitives.UniformGrid>(rig.Dialog, "KeypadGrid").BringIntoView();
            else
                rig.Plus("clear").BringIntoView();
            UiShot.Settle(4);
        }
        var cash = rig.Dialog.GetVisualDescendants().OfType<Button>()
            .Where(b => (b.Classes.Contains("pay-add") || (!oneColumn && b.Classes.Contains("pay-quick"))) && b.IsEffectivelyVisible).ToList();
        rig.Save("cash-" + shot);
        rig.AddButtons.Should().HaveCount(6);
        Check("quickpay-cash", cash);
        if (!oneColumn)
        {
            var plate = rig.Dialog.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("result-plate") && b.IsEffectivelyVisible);
            In(plate).Bottom.Should().BeLessThanOrEqualTo(scroll.Viewport.Height + 0.5, $"«Сдача» под кнопками видна без прокрутки {tag}");
        }

        if (theme == UiTheme.Touch)
        {
            var keypad = UiDrive.Find<Avalonia.Controls.Primitives.UniformGrid>(rig.Dialog, "KeypadGrid");
            keypad.IsEffectivelyVisible.Should().BeTrue($"в «Сенсорной» теме есть цифровой блок {tag}");
            var keys = keypad.Children.OfType<Button>().ToList();
            In(keypad).Bottom.Should().BeLessThanOrEqualTo(scroll.Viewport.Height + 0.5, $"цифровой блок виден без прокрутки {tag}: {In(keypad).Bottom:0} > {scroll.Viewport.Height:0}");
            if (oneColumn)
                rig.Save("keypad-" + shot);
            Check("quickpay-keypad", cash.Concat(keys).ToList());
            UiDrive.Find<Grid>(rig.Dialog, "CashAddSide").IsEffectivelyVisible.Should().BeTrue($"«+» сбоку от цифрового блока {tag}");
            UiDrive.Find<Avalonia.Controls.Primitives.UniformGrid>(rig.Dialog, "CashAddGrid").IsEffectivelyVisible.Should().BeFalse($"отдельного ряда при блоке нет {tag}");
        }

        rig.Vm.IsTransfer = true;
        UiShot.Settle(8);
        if (oneColumn)
        {
            rig.BankButtons[^1].BringIntoView();
            UiShot.Settle(4);
        }
        rig.Save("bank-" + shot);
        rig.BankButtons.Should().HaveCount(4);
        Check("quickpay-bank", rig.BankButtons);
        WholeWords(rig, tag);

        // Три банка — слова подлиннее («ЭкоИсламикБанк», 14 знаков) тоже целиком.
        rig.Vm.Banks = new() { new BankAccount { BankName = "ЭкоИсламикБанк" }, new BankAccount { BankName = "Алма Финанс Банк" }, new BankAccount { BankName = "MBank" } };
        rig.Vm.SelectedBank = rig.Vm.Banks[0];
        UiShot.Settle(6);
        rig.BankButtons.Should().HaveCount(3);
        rig.Save("bank3-" + shot);
        WholeWords(rig, tag);
    }

    /// <summary>Название банка в кнопке не урезано многоточием и не порвано посередине слова.</summary>
    private static void WholeWords(Rig rig, string tag)
    {
        foreach (var b in rig.BankButtons)
        {
            var text = b.GetVisualDescendants().OfType<TextBlock>().First();
            var lines = text.TextLayout.TextLines;
            lines.Should().NotContain(l => l.HasCollapsed, $"название банка «{text.Text}» не урезано {tag}");
            lines.Sum(l => l.Length).Should().BeGreaterThanOrEqualTo(text.Text!.Length, $"название «{text.Text}» показано целиком {tag}");
            var end = 0;
            foreach (var line in lines.Take(lines.Count - 1))
            {
                end += line.Length;
                (text.Text![end - 1] is ' ' or '-' || text.Text[end] == ' ').Should().BeTrue($"«{text.Text}» не рвётся посередине слова {tag}");
            }
        }
    }
}
