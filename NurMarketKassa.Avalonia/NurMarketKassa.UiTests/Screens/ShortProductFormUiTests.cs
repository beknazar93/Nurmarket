using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 (1.18.2, задача 4 «короткая форма нового товара»): по умолчанию форма прежняя, полная; кнопка «Короткая форма» оставляет основные поля,
/// «Дополнительно» возвращает остальное, «Всегда полная форма» выключает. Правка товара и быстрое добавление по скану не меняются.</summary>
[Collection("UiScenarios")]
public sealed class ShortProductFormUiTests : IDisposable
{
    private readonly bool? _saved = UserPreferences.Instance.ShortNewProductForm;

    public ShortProductFormUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        UserPreferences.Instance.ShortNewProductForm = null;
    }

    public void Dispose()
    {
        UserPreferences.Instance.ShortNewProductForm = _saved;
        UserPreferences.Instance.SaveToDisk();
        ModalShell.WorkingAreaForTests = null;
    }

    private static void Press(Window w, string name)
    {
        var button = UiDrive.Find<Button>(w, name);
        button.IsEffectivelyVisible.Should().BeTrue(name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(6, 20);
    }

    private static bool Shown(Window w, string name) => w.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name && c.IsEffectivelyVisible);

    private static int VisibleTabs(Window w) => UiDrive.Find<TabControl>(w, "ProductTabs").Items.OfType<TabItem>().Count(t => t.IsVisible);

    [AvaloniaFact]
    public async Task Full_form_by_default_short_on_request_and_remembered()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var dlg = new ProductEditDialog();
        int fullTabs;
        try
        {
            using var _ = UiShot.Render(dlg);
            UiShot.Settle(6, 20);
            dlg.IsShortForm.Should().BeFalse("по умолчанию форма как раньше");
            fullTabs = VisibleTabs(dlg);
            fullTabs.Should().BeGreaterThanOrEqualTo(4);
            Shown(dlg, "HotkeyToggleButton").Should().BeTrue();
            Shown(dlg, "ShortFormMoreButton").Should().BeFalse();

            Press(dlg, "ShortFormOnButton");
            UserPreferences.Instance.ShortNewProductForm.Should().BeTrue();
            dlg.IsShortForm.Should().BeTrue();
            VisibleTabs(dlg).Should().Be(1, "остаётся только «Основное»");
            Shown(dlg, "HotkeyToggleButton").Should().BeFalse();
            Shown(dlg, "ShortFormOnButton").Should().BeFalse();
            Shown(dlg, "NameBox").Should().BeTrue();
            Shown(dlg, "BarcodeBox").Should().BeTrue();
            Shown(dlg, "UnitPicker").Should().BeTrue();
            Shown(dlg, "SalePriceStack").Should().BeTrue();
            Shown(dlg, "NoFactoryBarcodeCheck").Should().BeTrue();

            Press(dlg, "ShortFormMoreButton");
            VisibleTabs(dlg).Should().Be(fullTabs);
            Shown(dlg, "HotkeyToggleButton").Should().BeTrue();
            UserPreferences.Instance.ShortNewProductForm.Should().BeTrue("«Дополнительно» — только для этого товара");

            Press(dlg, "ShortFormOnButton"); // свернуть обратно
            dlg.IsShortForm.Should().BeTrue();
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }

        var next = new ProductEditDialog();
        try
        {
            using var _ = UiShot.Render(next);
            UiShot.Settle(6, 20);
            next.IsShortForm.Should().BeTrue("выбор запомнен");
            Press(next, "ShortFormOffButton");
            UserPreferences.Instance.ShortNewProductForm.Should().BeNull();
            VisibleTabs(next).Should().Be(fullTabs);
            Shown(next, "HotkeyToggleButton").Should().BeTrue();
        }
        finally
        {
            next.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Existing_product_and_quick_add_are_not_touched()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.ShortNewProductForm = true;
        var bread = new CatalogProductTileVm("sf-bread", "Хлеб", "40.00 сом", false) { Barcode = "5852439227269", Unit = "шт", Quantity = 5 };
        foreach (var dlg in new[] { new ProductEditDialog(null!, bread), new ProductEditDialog(null!, null, quickAddMode: true) })
        {
            try
            {
                using var _ = UiShot.Render(dlg);
                UiShot.Settle(6, 20);
                dlg.IsShortForm.Should().BeFalse();
                Shown(dlg, "ShortFormOnButton").Should().BeFalse();
                Shown(dlg, "ShortFormMoreButton").Should().BeFalse();
                Shown(dlg, "HotkeyToggleButton").Should().Be(!dlg.IsQuickAddMode);
            }
            finally
            {
                dlg.Close();
                UiShot.Pump();
            }
        }
    }

    /// <summary>2026-12-04 (живая проверка, 1920×1080): короткая форма не помещалась в карточку — кнопки «Дополнительно» уходили под край прокрутки.</summary>
    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    public async Task Short_form_needs_no_scroll_on_full_hd(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        UserPreferences.Instance.ShortNewProductForm = true;
        ModalShell.WorkingAreaForTests = new Avalonia.Size(1920, 1040);
        var dlg = new ProductEditDialog();
        try
        {
            using var _ = UiShot.Render(dlg);
            UiShot.Settle(6, 20);
            UiDrive.Find<TextBlock>(dlg, "CostingFifoNote").IsVisible = true; // как на сервере с партиями (самый высокий вид)
            UiShot.Settle(6, 20);
            var scroll = UiDrive.Find<ScrollViewer>(dlg, "MainTabScroll");
            var button = UiDrive.Find<Button>(dlg, "ShortFormOffButton");
            var bottom = button.TranslatePoint(new Avalonia.Point(0, button.Bounds.Height), scroll)!.Value.Y;
            bottom.Should().BeLessThanOrEqualTo(scroll.Bounds.Height + 0.5, "вся короткая форма видна без прокрутки (окно {0:0})", dlg.Bounds.Height);
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-04 (живая проверка): запас под экранную клавиатуру давал в короткой форме пустую прокрутку (~180 точек), и верхние поля уезжали за край.
    /// Запас появляется, только когда поле тронули пальцем (сенсорный режим); мышью — нет.</summary>
    [AvaloniaFact]
    public async Task Short_form_has_no_empty_scroll_until_a_finger_touches_a_field()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var savedMode = UserPreferences.Instance.TouchMode;
        var savedKeyboard = UserPreferences.Instance.AutoShowTouchKeyboard;
        UserPreferences.Instance.ShortNewProductForm = true;
        UserPreferences.Instance.TouchMode = "off";
        UserPreferences.Instance.AutoShowTouchKeyboard = false; // настоящую клавиатуру Windows тест не открывает
        ModalShell.WorkingAreaForTests = new Avalonia.Size(1366, 728);
        var dlg = new ProductEditDialog();
        try
        {
            using var _ = UiShot.Render(dlg);
            UiShot.Settle(8, 20);
            var scroll = UiDrive.Find<ScrollViewer>(dlg, "MainTabScroll");
            var stack = UiDrive.Find<StackPanel>(dlg, "MainTabStack");
            var last = UiDrive.Find<Button>(dlg, "ShortFormOffButton");
            double Needed() => Math.Max(scroll.Viewport.Height, last.TranslatePoint(new Avalonia.Point(0, last.Bounds.Height), (Avalonia.Visual)scroll.Content!)!.Value.Y);
            stack.Margin.Bottom.Should().Be(0);
            scroll.Extent.Height.Should().BeLessThanOrEqualTo(Needed() + 40, "пустой прокрутки под формой нет");

            var name = UiDrive.Find<TextBox>(dlg, "NameBox");
            UiDrive.Click(dlg, name);
            UiShot.Settle(4, 20);
            stack.Margin.Bottom.Should().Be(0, "мышь запаса не требует");

            UserPreferences.Instance.TouchMode = "on"; // палец, который Windows видит как мышь
            UiDrive.Click(dlg, name);
            UiShot.Settle(4, 20);
            stack.Margin.Bottom.Should().Be(240, "под экранную клавиатуру есть запас прокрутки");
        }
        finally
        {
            dlg.Close();
            UiShot.Pump();
            UserPreferences.Instance.TouchMode = savedMode;
            UserPreferences.Instance.AutoShowTouchKeyboard = savedKeyboard;
        }
    }

    public static IEnumerable<object[]> Matrix() => NewWindowCheck.Matrix();

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Short_form_fits_and_nothing_overlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        UserPreferences.Instance.ShortNewProductForm = true;
        await NewWindowCheck.Check(() => new ProductEditDialog(), "short-product", theme, lang, new UiSize(w, h));
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Full_form_with_the_new_button_fits(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => new ProductEditDialog(), "full-product", theme, lang, new UiSize(w, h));
    }
}
