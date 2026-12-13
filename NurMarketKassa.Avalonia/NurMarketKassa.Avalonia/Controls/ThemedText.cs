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

    protected override Type StyleKeyOverride => typeof(TextBlock);
}
