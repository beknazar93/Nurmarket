using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-02 (владелец: «отступы верху и внизу в товарном чеке — редактирование и сохранение параметров печати тоже добавь!»): в «Редакторе чека» — «Отступ сверху/снизу» (0–30 мм)
/// и QR; те же настройки, что у карточки «Печать → Отступы и QR чека». Проверки: поля видны и не налезают (1024×600 и 1366×768, ru/ky/uz); значения из редактора попадают в черновик и в
/// предпросмотр (пустое место сверху/снизу), пустое поле не меняет; «Отмена» сохранённое не трогает; «Сохранить» пишет в настройки; «Сбросить отступы и QR» — с подтверждением, в настройки
/// только после «Сохранить»; «Тест-печать» идёт с отступами редактора, а потом настройки возвращаются; нижняя строка (кнопки) не прыгает от длинного сообщения.</summary>
[Collection("UiScenarios")]
public sealed class ReceiptEditorMarginsUiTests : IDisposable
{
    private readonly string? _oldTemplate = UserPreferences.Instance.ReceiptTemplateJson;
    private readonly ReceiptTapeLook _oldLook = ReceiptTapeLook.From(UserPreferences.Instance);
    private readonly string? _oldCaption = UserPreferences.Instance.ReceiptQrCaption;

    public ReceiptEditorMarginsUiTests() => TestHost.Ensure();

    public void Dispose()
    {
        ReceiptEditorWindow.ConfirmOverride = null;
        ReceiptEditorWindow.TestPrintOverride = null;
        ReceiptEditorWindow.TestPrintLookProbe = null;
        UserPreferences.Instance.ReceiptTemplateJson = _oldTemplate;
        _oldLook.ApplyTo(UserPreferences.Instance);
        UserPreferences.Instance.ReceiptQrCaption = _oldCaption;
        ModalShell.WorkingAreaForTests = null;
    }

    public static IEnumerable<object[]> Cases() =>
        new (int W, int H)[] { (1024, 600), (1366, 768) }
            .SelectMany(s => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }.Select(l => new object[] { s.W, s.H, l }));

    private static List<NumericUpDown> Margins(Window w) => w.GetVisualDescendants().OfType<NumericUpDown>().ToList();

    private static void ClickScrolled(Window w, Button b)
    {
        b.BringIntoView(); // кнопка внизу прокручиваемой левой колонки
        UiShot.Settle(3);
        b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); // кнопка может оставаться под краем прокрутки — нажатие мышью по координатам не попало бы
        UiShot.Settle(3);
    }

    private static Border Gap(Window w, string name) => w.GetVisualDescendants().OfType<Border>().First(b => b.Name == name);

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task Editor_MarginFields_Visible_NoOverlap_FooterStable(int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        UserPreferences.Instance.ReceiptTemplateJson = null;
        ModalShell.WorkingAreaForTests = new Size(width, height);
        var tag = $"{width}x{height} {lang}";
        var w = new ReceiptEditorWindow();
        try
        {
            using (var _ = UiShot.Render(w, new UiSize(width, height))) { }
            UiShot.Settle(4);
            w.Bounds.Height.Should().BeLessThanOrEqualTo(height, $"окно не выше экрана ({tag})");
            var fields = Margins(w);
            fields.Should().HaveCount(2, "«Отступ сверху» и «Отступ снизу»");
            foreach (var f in fields)
            {
                f.Bounds.Height.Should().BeGreaterThanOrEqualTo(44, $"поле отступа — цель нажатия не меньше 44 ({tag})");
                f.Bounds.Width.Should().BeGreaterThan(80, $"поле шире ладони текста ({tag})");
            }
            // Поля стоят одно под другим, не налезают друг на друга.
            var a = new Rect(fields[0].Bounds.Size).TransformToAABB(fields[0].TransformToVisual(w)!.Value);
            var b = new Rect(fields[1].Bounds.Size).TransformToAABB(fields[1].TransformToVisual(w)!.Value);
            a.Intersects(b).Should().BeFalse($"поля отступов не налезают друг на друга ({tag})");

            // Нижняя строка: длинное сообщение не двигает кнопки.
            var save = UiDrive.ButtonByText(w, Tr.T("Сохранить", "Сактоо", "Save", "Kaydet", "Saqlash"));
            var before = save.TransformToVisual(w)!.Value;
            var status = w.GetVisualDescendants().OfType<TextBlock>().First(t => t.TextWrapping == Avalonia.Media.TextWrapping.Wrap && t.MinHeight >= 34);
            status.Text = string.Join(" ", Enumerable.Repeat("Очень длинное сообщение о состоянии печати, которое переносится на несколько строк.", 6));
            UiShot.Settle(3);
            save.TransformToVisual(w)!.Value.Should().Be(before, $"«Сохранить» не прыгает от длинного сообщения ({tag})");
            var rect = new Rect(save.Bounds.Size).TransformToAABB(save.TransformToVisual(w)!.Value);
            rect.Bottom.Should().BeLessThanOrEqualTo(w.Bounds.Height + 0.5, $"«Сохранить» внутри окна ({tag})");
        }
        finally
        {
            w.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Editor_Margins_Preview_Cancel_Save_Reset_TestPrint()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.ReceiptTemplateJson = null;
        var prefs = UserPreferences.Instance;
        new ReceiptTapeLook(3, 9, 2, 0, "Мой QR").ApplyTo(prefs);
        ModalShell.WorkingAreaForTests = new Size(1366, 768);

        // 1) Отмена: правки в редакторе настройки не меняют.
        var w = new ReceiptEditorWindow();
        using (var _ = UiShot.Render(w, new UiSize(1366, 768))) { }
        UiShot.Settle(3);
        w.LookForTests.Should().Be(new ReceiptTapeLook(3, 9, 2, 0, "Мой QR"), "редактор открывается с сохранёнными значениями");
        var f = Margins(w);
        f[0].Value = 12;
        f[1].Value = 20;
        UiShot.Settle(3);
        w.LookForTests.TopMm.Should().Be(12);
        w.LookForTests.BottomMm.Should().Be(20);
        Gap(w, "ReceiptTopGap").Height.Should().BeApproximately(12 * 4.8, 0.01, "предпросмотр: пустое место сверху в масштабе");
        Gap(w, "ReceiptBottomGap").Height.Should().BeApproximately(20 * 4.8, 0.01, "предпросмотр: пустое место снизу в масштабе");
        f[0].Value = null; // пустое поле — не меняет
        UiShot.Settle(2);
        w.LookForTests.TopMm.Should().Be(12, "пустое/нечисловое значение не меняет прежнее");
        UiDrive.Click(w, UiDrive.ButtonByText(w, "Отмена"));
        UiShot.Settle(2);
        w.Saved.Should().BeFalse();
        (prefs.ReceiptTopMarginMm, prefs.ReceiptBottomMarginMm, prefs.ReceiptQrSize, prefs.ReceiptQrAlign, prefs.ReceiptQrCaption).Should().Be((3, 9, 2, 0, "Мой QR"), "«Отмена» сохранённое не сбрасывает");

        // 2) Тест-печать идёт с отступами редактора, потом настройки возвращаются.
        ReceiptTapeLook? probed = null;
        ReceiptEditorWindow.TestPrintLookProbe = l => probed = l;
        var printed = new List<string>();
        ReceiptEditorWindow.TestPrintOverride = t => { printed.Add(t); return Task.FromResult<string?>(null); };
        var w2 = new ReceiptEditorWindow();
        using (var _ = UiShot.Render(w2, new UiSize(1366, 768))) { }
        var f2 = Margins(w2);
        f2[0].Value = 10;
        f2[1].Value = 15;
        UiShot.Settle(2);
        UiDrive.Click(w2, UiDrive.ButtonByText(w2, "Тест-печать"));
        UiRobot.WaitFor(() => printed.Count == 1).Should().BeTrue();
        probed!.Value.TopMm.Should().Be(10);
        probed!.Value.BottomMm.Should().Be(15);
        prefs.ReceiptTopMarginMm.Should().Be(3, "после пробной печати настройки вернулись");
        prefs.ReceiptBottomMarginMm.Should().Be(9);

        // 3) Сбросить отступы и QR — спрашивает; «нет» ничего не меняет, «да» — по умолчанию в редакторе, в настройках — только после «Сохранить».
        var asked = 0;
        ReceiptEditorWindow.ConfirmOverride = _ => { asked++; return Task.FromResult(false); };
        ClickScrolled(w2, UiDrive.ButtonByText(w2, "Сбросить отступы"));
        UiShot.Settle(2);
        asked.Should().Be(1);
        w2.LookForTests.TopMm.Should().Be(10, "«Нет» — без изменений");
        ReceiptEditorWindow.ConfirmOverride = _ => { asked++; return Task.FromResult(true); };
        ClickScrolled(w2, UiDrive.ButtonByText(w2, "Сбросить отступы"));
        UiShot.Settle(3);
        w2.LookForTests.Should().Be(ReceiptTapeLook.Default);
        prefs.ReceiptTopMarginMm.Should().Be(3, "сброс попадает в настройки только после «Сохранить»");

        // 4) Сохранить: значения в настройках (а в карточку страницы «Печать» вернётся SavedLook).
        Margins(w2)[0].Value = 7;
        Margins(w2)[1].Value = 11;
        UiShot.Settle(2);
        UiDrive.Click(w2, UiDrive.ButtonByText(w2, "Сохранить"));
        UiShot.Settle(3);
        w2.Saved.Should().BeTrue();
        prefs.ReceiptTopMarginMm.Should().Be(7);
        prefs.ReceiptBottomMarginMm.Should().Be(11);
        w2.SavedLook.Should().Be(new ReceiptTapeLook(7, 11, 1, 1, null));
    }
}
