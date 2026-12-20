using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Layout;
using Avalonia.Media;

namespace Rongta.Editor;

/// <summary>2026-12-19: перевод надписей. Редактор написан на русском; касса ставит сюда свою функцию (русская строка → строка на языке кассы, не нашла — та же строка).
/// Так на ky/uz/en/tr переведено то, что есть в таблице кассы (вкладки, кнопки, главные подсказки), остальное остаётся русским.</summary>
public static class Loc
{
    public static Func<string, string> Translate { get; set; } = s => s;

    internal static string T(string ru) => Translate(ru);

    /// <summary>2026-12-19: перевод на ВЫБРАННЫЙ язык (код ru, ky, en, tr, uz), а не на язык кассы: нужен для надписей, которые печатаются на бумажной этикетке.
    /// Касса ставит сюда таблицу переводов; по умолчанию текст не меняется (тесты, русский).</summary>
    public static Func<string, string, string> TranslateTo { get; set; } = (_, s) => s;

    /// <summary>Код языка кассы (ru, ky, en, tr, uz): по нему определяется язык этикетки «как в кассе».</summary>
    public static Func<string> KassaLanguage { get; set; } = () => "ru";

    /// <summary>2026-12-19: строка с местами под значения: <c>Loc.F("Убрано: {0}", имя)</c>. Порядок слов у языков разный, поэтому переводится вся фраза целиком, а значения подставляются после.</summary>
    // 2026-12-19: кривой перевод не должен ронять редактор — тогда русская фраза.
    internal static string F(string ruFormat, params object[] args)
    {
        try { return string.Format(Translate(ruFormat), args); }
        catch (FormatException) { return string.Format(ruFormat, args); }
    }
}

/// <summary>Короткие кирпичики экрана. Вид задан классами в EditorStyles.axaml.</summary>
internal static class Ui
{
    private static readonly Dictionary<string, Geometry> Icons = new Dictionary<string, string>
    {
        ["undo"] = "M9,14 L4,9 9,4 M4,9 H14 A6,6 0 0 1 14,21 H11",
        ["redo"] = "M15,14 L20,9 15,4 M20,9 H10 A6,6 0 0 0 10,21 H13",
        ["send"] = "M12,4 V15 M7,10 L12,15 17,10 M4,20 H20",
        ["trash"] = "M4,7 H20 M9,7 V4 H15 V7 M6,7 L7,20 H17 L18,7",
        ["up"] = "M6,14 L12,8 18,14",
        ["down"] = "M6,10 L12,16 18,10",
        ["left"] = "M14,6 L8,12 14,18",
        ["right"] = "M10,6 L16,12 10,18",
        ["search"] = "M10,4 A6,6 0 1 1 9.99,4 M14.5,14.5 L20,20",
    }.ToDictionary(p => p.Key, p => (Geometry)StreamGeometry.Parse(p.Value));

    public static TextBlock Text(string t, string cls = "body") => new() { Text = Loc.T(t), Classes = { cls }, TextWrapping = TextWrapping.Wrap };

    /// <summary>Текст как есть, без перевода: названия товаров, адреса, числа.</summary>
    public static TextBlock Raw(string t, string cls = "body") => new() { Text = t, Classes = { cls }, TextWrapping = TextWrapping.Wrap };

    public static Control Icon(string name)
    {
        var p = new Path { Data = Icons[name], Width = 24, Height = 24, StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Classes = { "icon" } };
        return new Viewbox { Width = 18, Height = 18, Child = p };
    }

    public static Button Button(string text, Action click, string cls = "", string? icon = null)
    {
        text = Loc.T(text);
        object content = text;
        if (icon is not null)
            content = text.Length == 0 ? Icon(icon) : Row(8, Icon(icon), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = content, Classes = { "rg" } };
        foreach (var c in cls.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            b.Classes.Add(c);
        b.Click += (_, _) => click();
        return b;
    }

    public static Button Tip(this Button b, string tip)
    {
        tip = Loc.T(tip);
        ToolTip.SetTip(b, tip);
        Avalonia.Automation.AutomationProperties.SetName(b, tip);
        return b;
    }

    public static StackPanel Row(double gap, params Control[] items) => Stack(Orientation.Horizontal, gap, items);
    public static StackPanel Col(double gap, params Control[] items) => Stack(Orientation.Vertical, gap, items);

    private static StackPanel Stack(Orientation o, double gap, Control[] items)
    {
        var s = new StackPanel { Orientation = o, Spacing = gap };
        s.Children.AddRange(items);
        return s;
    }

    /// <summary>Сетка из колонок: "240,*,280".</summary>
    public static Grid Columns(string widths, params Control[] items)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(widths) };
        for (var i = 0; i < items.Length; i++)
        {
            Grid.SetColumn(items[i], i);
            g.Children.Add(items[i]);
        }
        return g;
    }

    public static Grid Rows(string heights, params Control[] items)
    {
        var g = new Grid { RowDefinitions = new RowDefinitions(heights) };
        for (var i = 0; i < items.Length; i++)
        {
            Grid.SetRow(items[i], i);
            g.Children.Add(items[i]);
        }
        return g;
    }

    public static Border Panel(Control child, string cls = "") 
    {
        var b = new Border { Child = child, Classes = { "panel" } };
        if (cls.Length > 0)
            b.Classes.Add(cls);
        return b;
    }

    public static ScrollViewer Scroll(Control child)
    {
        child.Margin = new Thickness(0, 0, 10, 0); // место под полосу прокрутки
        return new ScrollViewer { Content = child, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    public static TextBox Input(string text, string hint, Action<string> done)
    {
        var t = new TextBox { Text = text, Watermark = Loc.T(hint), Classes = { "rg" } }; // 2026-12-19: подсказка в пустом поле тоже переводится
        var last = text;
        void Commit()
        {
            if (t.Text == last)
                return;
            last = t.Text ?? "";
            done(last);
        }
        t.LostFocus += (_, _) => Commit();
        t.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
                Commit();
        };
        return t;
    }

    public static Control Labeled(string title, Control field) => Col(5, Text(title, "label"), field);

    public static bool Money(string? s, out decimal v) =>
        decimal.TryParse((s ?? "").Trim().Replace(" ", "").Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out v) && v < 1_000_000;
}
