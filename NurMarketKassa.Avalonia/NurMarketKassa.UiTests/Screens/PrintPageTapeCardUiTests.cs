using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-01 (владелец: «QR невозможно настроить», «очень большой отступ сверху и снизу», «кнопки танцуют»): карточка «Отступы и QR чека» на странице «Печать»:
/// все поля (отступы сверху/снизу, размер, положение, подпись) и кнопка «Пробная печать QR» видны, не налезают друг на друга и на подписи, не шире окна, текст не обрезан;
/// на 1024×600 и 1366×768 в ru, ky, uz положение элементов в карточке не меняется от размера окна (один столбец). Предпросмотр «бумаги» показывает отступы.</summary>
[Collection("UiScenarios")]
public sealed class PrintPageTapeCardUiTests
{
    public static IEnumerable<object[]> Cases() =>
        new (int W, int H)[] { (1024, 600), (1366, 768) }
            .SelectMany(s => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }.Select(l => new object[] { s.W, s.H, l }));

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", _ => "ru" };

    private static bool Shown(Visual v)
    {
        for (Visual? cur = v; cur is not null; cur = cur.GetVisualParent())
            if (!cur.IsVisible || cur.Opacity <= 0.01)
                return false;
        return v.Bounds.Width > 0 && v.Bounds.Height > 0;
    }

    private static Rect RectIn(Visual v, Visual root) => new(v.TranslatePoint(default, root) ?? default, v.Bounds.Size);

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task Tape_card_fields_are_visible_do_not_overlap_and_keep_their_place(int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var window = TestHost.Services.GetRequiredService<PosSettingsWindow>();
        using (var _ = UiShot.Render(window, new UiSize(width, height))) { }
        window.SelectNavTab("print");
        UiShot.Settle(6, 40);
        if (window.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault(c => c.Name == "ReceiptEnabledCheck") is { } enabled)
            enabled.IsChecked = true;
        UiShot.Settle(6, 40);

        var card = window.GetVisualDescendants().OfType<ReceiptTapeSettingsCard>().Single();
        Shown(card).Should().BeTrue("карточка «Отступы и QR чека» видна на странице «Печать»");

        var fields = card.GetVisualDescendants().Where(v => v is NumericUpDown or ComboBox or TextBox && Shown(v) && !v.GetVisualAncestors().Any(a => a is NumericUpDown or ComboBox && !ReferenceEquals(a, v))).ToList();
        fields.Count.Should().BeGreaterThanOrEqualTo(5, "отступ сверху, снизу, размер, положение, подпись");
        card.TestButton.IsVisible.Should().BeTrue();
        Shown(card.TestButton).Should().BeTrue();

        var rects = fields.Select(f => RectIn(f, window)).Append(RectIn(card.TestButton, window)).ToList();
        for (var i = 0; i < rects.Count; i++)
        {
            (rects[i].Left >= -0.5 && rects[i].Right <= window.Bounds.Width + 0.5).Should().BeTrue($"элемент {rects[i]} в пределах ширины окна ({width}x{height} {lang})");
            for (var j = i + 1; j < rects.Count; j++)
            {
                var inter = rects[i].Intersect(rects[j]);
                (inter.Width > 2 && inter.Height > 2).Should().BeFalse($"элементы не перекрываются ({width}x{height} {lang}): {rects[i]} и {rects[j]}");
            }
        }
        foreach (var l in card.GetVisualDescendants().OfType<TextBlock>().Where(t => Shown(t) && !string.IsNullOrWhiteSpace(t.Text) && !t.GetVisualAncestors().Any(a => a is Button or ComboBox)))
        {
            var lr = RectIn(l, window);
            foreach (var r in rects)
            {
                var inter = lr.Intersect(r);
                (inter.Width > 2 && inter.Height > 2).Should().BeFalse($"подпись «{l.Text}» не налезает на поле {r} ({width}x{height} {lang})");
            }
        }
        TextClipChecker.Find(window, "print-tape", Code(lang)).Where(v => v.Detail.Contains("отступ", StringComparison.OrdinalIgnoreCase) || v.Detail.Contains("QR"))
            .Select(v => v.Key + " — " + v.Detail).ToList().Should().BeEmpty($"текст карточки не обрезан ({width}x{height} {lang})");

        // Положение внутри карточки не зависит от размера окна: поля идут одним столбцом слева, кнопка — тоже слева (проверяем отступ от левого края карточки).
        var cardLeft = RectIn(card, window).Left;
        foreach (var f in fields)
            (RectIn(f, window).Left - cardLeft).Should().BeInRange(15.5, 17.5, "поля начинаются от левого поля карточки (16 px)");
        (RectIn(card.TestButton, window).Left - cardLeft).Should().BeInRange(15.5, 17.5, "кнопка не «гуляет»: всегда слева");
    }

    [AvaloniaFact]
    public async Task Preview_paper_shows_top_and_bottom_margins_in_half_scale()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var card = new ReceiptTapeSettingsCard();
        var window = new Window { Content = card };
        using (var _ = UiShot.Render(window, new UiSize(900, 1400))) { }
        UiShot.Settle(4, 30);
        var paper = card.GetVisualDescendants().OfType<Border>().First(b => Math.Abs(b.Width - ReceiptTapeSettingsCard.PaperPx) < 0.1);
        var body = (StackPanel)paper.Child!;
        var before = body.Bounds.Height;
        var prefs = new UserPreferences { ReceiptTopMarginMm = 10, ReceiptBottomMarginMm = 20, ReceiptQrSize = 1, ReceiptQrAlign = 0 };
        card.Load(prefs);
        UiShot.Settle(4, 30);
        var first = (Border)body.Children[0];
        first.Height.Should().Be(40, "10 мм сверху = 40 px (масштаб 1:2, 1 мм = 4 px)");
        body.Children.OfType<Border>().Where(b => Math.Abs(b.Height - 80) < 0.1).Should().NotBeEmpty("20 мм снизу = 80 px");
        card.TopMm.Should().Be(10);
        card.BottomMm.Should().Be(20);
        card.AlignIndex.Should().Be(0);
        before.Should().BeGreaterThan(0);

        var saved = new UserPreferences();
        card.Apply(saved);
        saved.ReceiptTopMarginMm.Should().Be(10);
        saved.ReceiptBottomMarginMm.Should().Be(20);
        saved.ReceiptQrAlign.Should().Be(0);
        saved.ReceiptQrCaption.Should().BeNull("подпись не менялась — стандартная");
    }
}
