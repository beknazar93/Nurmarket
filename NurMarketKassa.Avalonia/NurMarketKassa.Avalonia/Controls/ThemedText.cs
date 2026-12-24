using System;
using Avalonia;
using Avalonia.Controls;

namespace NurMarketKassa.AvaloniaHost.Controls;

/// <summary>2026-12-13 (аудит 13.12, пакет 7): TextBlock, у которого размер шрифта берётся из общей шкалы темы
/// (NurFontCaption / NurFontBody / NurFontSubtitle…) привязкой, а не зашитым числом, — в сенсорном виде и при смене масштаба шрифт растёт сам.
/// Нужен там, где TextBlock создаётся в коде одной строкой-инициализатором (<c>new ThemedText("NurFontBody") { Text = … }</c>).
/// Внешне — обычный TextBlock (стили берутся от TextBlock).</summary>
public sealed class ThemedText : TextBlock
{
    public ThemedText(string fontKey)
    {
        this.Bind(FontSizeProperty, this.GetResourceObservable(fontKey, v => v is double d ? d : 14d));
    }

    /// <summary>2026-12-19 (аудит программы владельца): ближайший токен шкалы для размера, заданного числом (окна, где размер приходит параметром: Heading(…, 15)).
    /// ≤13 — Caption (12,5), ≤15 — Body (14), ≤17,5 — Subtitle (16), дальше — Title (20); больше 22 — Display (26).</summary>
    public static string TokenFor(double size) =>
        size <= 13.25 ? "NurFontCaption" : size <= 15.25 ? "NurFontBody" : size <= 17.5 ? "NurFontSubtitle" : size <= 22 ? "NurFontTitle" : "NurFontDisplay";

    /// <summary>2026-12-24 (аудит кассы №9, Д-1): то же для уже созданного элемента (TextBlock, Button, TextBox…) — размер шрифта привязкой к токену шкалы темы.
    /// Возвращает тот же элемент, чтобы писать в инициализаторе: <c>ThemedText.Font(new Button { … }, "NurFontTitle")</c>.</summary>
    public static T Font<T>(T control, string fontKey) where T : Control
    {
        control.Bind(Avalonia.Controls.Documents.TextElement.FontSizeProperty, control.GetResourceObservable(fontKey, v => v is double d ? d : 14d));
        return control;
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);
}
