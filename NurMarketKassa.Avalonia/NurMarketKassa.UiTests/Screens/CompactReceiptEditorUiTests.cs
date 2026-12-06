using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 (компактный чек): выбор вида чека в карточке «Печать» и в редакторе чека; предпросмотр компактного — картинкой; «Отмена» сохранённое
/// не меняет, «Сохранить» пишет; поле не налезает на соседние на 1024×600.</summary>
[Collection("UiScenarios")]
public sealed class CompactReceiptEditorUiTests : IDisposable
{
    private readonly string? _oldTemplate = UserPreferences.Instance.ReceiptTemplateJson;
    private readonly bool _oldCompact = UserPreferences.Instance.ReceiptCompact;

    public CompactReceiptEditorUiTests() => TestHost.Ensure();

    public void Dispose()
    {
        UserPreferences.Instance.ReceiptTemplateJson = _oldTemplate;
        UserPreferences.Instance.ReceiptCompact = _oldCompact;
        ModalShell.WorkingAreaForTests = null;
    }

    private static ComboBox Style(Visual root) => root.GetVisualDescendants().OfType<ComboBox>().First(c => c.Name == "ReceiptStyleCombo");

    private static Image? Picture(Visual root) => root.GetVisualDescendants().OfType<Image>().FirstOrDefault(i => i.Name == "ReceiptCompactImage");

    [AvaloniaFact]
    public async Task Editor_Compact_Preview_Cancel_Save()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.ReceiptTemplateJson = null;
        UserPreferences.Instance.ReceiptCompact = false;
        ModalShell.WorkingAreaForTests = new Size(1024, 600);

        var w = new ReceiptEditorWindow();
        using (var _ = UiShot.Render(w, new UiSize(1024, 600))) { }
        Picture(w).Should().BeNull("по умолчанию — прежний чек строками");
        var combo = Style(w);
        combo.Bounds.Height.Should().BeGreaterThanOrEqualTo(44);
        combo.SelectedIndex = 1;
        UiShot.Settle(4);
        var picture = Picture(w);
        picture.Should().NotBeNull();
        picture!.Bounds.Height.Should().BeGreaterThan(200);
        // 2026-12-04 (живая проверка): пояснения правой колонки переносятся по её ширине, а не обрезаются
        foreach (var start in new[] { "Так напечатает принтер", "Ширину ленты принтера" })
        {
            var note = w.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text?.StartsWith(start, StringComparison.Ordinal) == true);
            var column = note.GetVisualAncestors().OfType<ScrollViewer>().First();
            note.TranslatePoint(new Point(note.Bounds.Width, 0), column)!.Value.X.Should().BeLessThanOrEqualTo(column.Bounds.Width + 0.5, start);
            note.TextLayout.TextLines.Count.Should().BeGreaterThan(1, start);
            note.TextLayout.WidthIncludingTrailingWhitespace.Should().BeLessThanOrEqualTo(note.Bounds.Width + 1, start);
        }
        using (var shot = UiShot.Render(w, new UiSize(1024, 600)))
        {
            if (Environment.GetEnvironmentVariable("NURMARKET_RECEIPT_SAMPLES") is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
                using var data = shot.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.Combine(folder, "editor_compact_1024x600.png"), data.ToArray());
            }
        }
        w.Close();
        UiShot.Pump();
        UserPreferences.Instance.ReceiptCompact.Should().BeFalse("закрыли без «Сохранить»");

        var second = new ReceiptEditorWindow(compact: true);
        using (var _ = UiShot.Render(second, new UiSize(1024, 600))) { }
        Picture(second).Should().NotBeNull();
        var save = UiDrive.ButtonByText(second, "Сохранить");
        save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(3);
        second.Saved.Should().BeTrue();
        second.SavedCompact.Should().BeTrue();
        UserPreferences.Instance.ReceiptCompact.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task TapeCard_KeepsChosenStyle()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UserPreferences.Instance.ReceiptCompact = false;
        var card = new ReceiptTapeSettingsCard();
        card.Compact.Should().BeFalse();
        card.Compact = true;
        card.SetLook(ReceiptTapeLook.Default);
        card.Compact.Should().BeTrue("редактор вернул отступы и QR — вид чека не сбрасывается");
        var target = new UserPreferences();
        card.Apply(target);
        target.ReceiptCompact.Should().BeTrue();
        card.Load(new UserPreferences());
        card.Compact.Should().BeFalse();
    }
}
