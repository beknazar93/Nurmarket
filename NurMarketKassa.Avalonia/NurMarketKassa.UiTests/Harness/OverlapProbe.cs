using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace NurMarketKassa.UiTests.Harness;

/// <summary>2026-11-28 (фото Tovi TQ8 1024×768: кнопки панели налезали на плитки, плитки друг на друга): проверка «видимые кнопки, поля и подписи не перекрывают друг друга»
/// по настоящей геометрии (прямоугольники в координатах окна с учётом масштаба-обёртки раздела и обрезки по ScrollViewer). Элементы, вложенные друг в друга (кнопка и её подпись), не
/// сравниваются; части шаблонов (стрелки списка, кнопки полей) — тоже. Элемент, ушедший за край прокручиваемой области, не считается (его не видно).</summary>
public static class OverlapProbe
{
    public sealed record Item(Control Control, Rect Rect, string Name);

    private static bool IsInteractive(Control c) =>
        c is Button or ToggleButton or CheckBox or RadioButton or TextBox or ComboBox or NumericUpDown or Slider or CalendarDatePicker or DatePicker or ListBoxItem;

    private static string Desc(Control c)
    {
        var text = c is TextBox tb ? tb.Watermark?.ToString() : UiDrive.TextOf(c);
        text = string.IsNullOrWhiteSpace(text) ? "" : " «" + (text.Length > 28 ? text[..28] + "…" : text.Replace('\n', ' ')) + "»";
        return c.GetType().Name + (string.IsNullOrEmpty(c.Name) ? "" : "#" + c.Name) + text;
    }

    /// <summary>Видимые элементы с прямоугольниками в координатах <paramref name="root"/>, обрезанными по областям прокрутки/обрезки.</summary>
    public static List<Item> Collect(Visual root, bool includeText = true)
    {
        var items = new List<Item>();
        foreach (var v in root.GetVisualDescendants())
        {
            if (v is not Control c || !c.IsEffectivelyVisible || c.Opacity <= 0.01 || c.Bounds.Width < 1 || c.Bounds.Height < 1)
                continue;
            var isText = c is TextBlock { Text.Length: > 0 };
            if (!IsInteractive(c) && !(includeText && isText))
                continue;
            if (c.TemplatedParent is not null && !(c is TextBlock))
                continue; // части шаблонов
            if (c is TextBlock tbk && (string.IsNullOrWhiteSpace(tbk.Text) || c.TemplatedParent is not null))
                continue;
            // вложенность: элемент внутри другого интерактивного или внутри Border-карточки не считается
            var nested = false;
            foreach (var a in c.GetVisualAncestors())
            {
                if (ReferenceEquals(a, root))
                    break;
                if (a is Control ac && IsInteractive(ac) && (ac is not ListBoxItem))
                {
                    nested = true;
                    break;
                }
                if (a is ComboBox or NumericUpDown or TextBox or DatePicker or CalendarDatePicker)
                {
                    nested = true;
                    break;
                }
            }
            if (nested)
                continue;
            var rect = Clip(c, root);
            if (rect is null || rect.Value.Width < 2 || rect.Value.Height < 2)
                continue;
            items.Add(new Item(c, rect.Value, Desc(c)));
        }
        return items;
    }

    /// <summary>Размер, который элемент занимает на самом деле: у однострочной подписи — ширина текста (а не вся выданная ширина колонки), выровненная по TextAlignment.</summary>
    private static Rect TextExtent(Control c)
    {
        if (c is not TextBlock t || string.IsNullOrEmpty(t.Text) || c.Bounds.Width <= 0)
            return new Rect(c.Bounds.Size);
        var ft = new Avalonia.Media.FormattedText(t.Text, System.Globalization.CultureInfo.CurrentUICulture, Avalonia.Media.FlowDirection.LeftToRight,
            new Avalonia.Media.Typeface(t.FontFamily, t.FontStyle, t.FontWeight), t.FontSize, null)
        { MaxTextWidth = c.Bounds.Width };
        var w = Math.Min(c.Bounds.Width, ft.Width);
        var hh = Math.Min(c.Bounds.Height, Math.Max(ft.Height, 1));
        var x = t.TextAlignment switch
        {
            Avalonia.Media.TextAlignment.Center => (c.Bounds.Width - w) / 2,
            Avalonia.Media.TextAlignment.Right or Avalonia.Media.TextAlignment.End => c.Bounds.Width - w,
            _ => 0,
        };
        return new Rect(x, 0, w, hh);
    }

    /// <summary>Прямоугольник элемента в координатах root, обрезанный по предкам, которые режут содержимое; null — целиком скрыт.</summary>
    private static Rect? Clip(Control c, Visual root)
    {
        if (c.TransformToVisual(root) is not { } m)
            return null;
        var rect = TextExtent(c).TransformToAABB(m);
        foreach (var a in c.GetVisualAncestors())
        {
            if (a is Control { ClipToBounds: true } or ScrollContentPresenter)
            {
                if (a.TransformToVisual(root) is { } am)
                {
                    var clip = new Rect(a.Bounds.Size).TransformToAABB(am);
                    rect = rect.Intersect(clip);
                    if (rect.Width <= 0 || rect.Height <= 0)
                        return null;
                }
            }
            if (ReferenceEquals(a, root))
                break;
        }
        return rect;
    }

    /// <summary>Пары видимых элементов, перекрытых больше чем на <paramref name="tolerance"/> px по обеим осям.</summary>
    public static List<string> Find(Visual root, double tolerance = 2, bool includeText = true)
    {
        var items = Collect(root, includeText);
        var found = new List<string>();
        for (var i = 0; i < items.Count; i++)
            for (var j = i + 1; j < items.Count; j++)
            {
                var a = items[i];
                var b = items[j];
                if (a.Control.GetVisualAncestors().Contains(b.Control) || b.Control.GetVisualAncestors().Contains(a.Control))
                    continue;
                var inter = a.Rect.Intersect(b.Rect);
                if (inter.Width > tolerance && inter.Height > tolerance)
                    found.Add($"{a.Name} ({a.Rect.X:0},{a.Rect.Y:0} {a.Rect.Width:0}×{a.Rect.Height:0}) ⨯ {b.Name} ({b.Rect.X:0},{b.Rect.Y:0} {b.Rect.Width:0}×{b.Rect.Height:0}) — {inter.Width:0}×{inter.Height:0}");
            }
        return found;
    }
}
