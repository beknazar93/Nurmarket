using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Rongta.Scales;

namespace Rongta.Editor;

/// <summary>Экран строится по списку RongtaSettings.All. Новая настройка = новая строка в том списке, здесь ничего менять не надо.</summary>
internal sealed class SettingsPage : UserControl
{
    private readonly RongtaEditorView _view;
    private readonly Dictionary<int, int> _changes = new();
    private readonly StackPanel _rows = Ui.Col(0), _categories = Ui.Col(4);
    private readonly TextBox _search = new() { Watermark = Loc.T("Найти настройку"), Classes = { "rg" } };
    private readonly TextBlock _count = Ui.Text("");
    private readonly Border _bar;
    private readonly Button _save;
    private string _category = RongtaSettings.All[0].Category;

    public SettingsPage(RongtaEditorView view)
    {
        _view = view;
        _save = Ui.Button("Записать на весы", Save, "go", "send");
        _count.VerticalAlignment = VerticalAlignment.Center;
        _bar = Ui.Panel(Ui.Columns("*,Auto,8,Auto", _count, Ui.Button("Отменить", () =>
        {
            _changes.Clear();
            Show();
        }), new Panel(), _save));
        _bar.Padding = new Thickness(16, 10);
        _bar.Margin = new Thickness(0, 12, 0, 0);
        _bar.IsVisible = false;
        var typed = new Coalescer(TimeSpan.FromMilliseconds(150), Show);
        _search.TextChanged += (_, _) => typed.Touch();
        Content = Ui.Columns("240,12,*", Ui.Panel(Ui.Scroll(Ui.Col(12, _search, _categories))), new Panel(), Ui.Rows("*,Auto", Ui.Panel(Ui.Scroll(_rows)), _bar));
        view.Hub.Loaded += () => Dispatcher.UIThread.Post(() =>
        {
            _changes.Clear();
            Show();
        });
        Show();
    }

    private int Value(RongtaSetting s) => _changes.TryGetValue(s.Offset, out var v) ? v : _view.Hub.Settings![s.Offset];

    private void Show()
    {
        _categories.Children.Clear();
        _rows.Children.Clear();
        foreach (var c in RongtaSettings.All.Select(s => s.Category).Distinct())
        {
            var b = Ui.Button(c, () =>
            {
                _category = c;
                _search.Text = "";
                Show();
            }, "wide start plain");
            b.Classes.Set("sel", c == _category && string.IsNullOrWhiteSpace(_search.Text));
            _categories.Children.Add(b);
        }
        ShowBar();
        if (_view.Hub.Settings is null)
        {
            _rows.Children.Add(Ui.Text(_view.Hub.Device is null ? "Сначала подключите весы на странице «Весы»." : "У этих весов настройки по сети не читаются."));
            return;
        }
        var q = _search.Text?.Trim() ?? "";
        var shown = RongtaSettings.All.Where(s => q.Length == 0 ? s.Category == _category
            : (s.Title + " " + s.Hint + " " + s.Category + " " + Loc.T(s.Title) + " " + Loc.T(s.Hint) + " " + Loc.T(s.Category)).Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList(); // 2026-12-19: ищем и по русскому, и по переведённому
        if (shown.Count == 0)
            _rows.Children.Add(Ui.Text("Ничего не нашлось. Попробуйте другое слово, например «дата»."));
        foreach (var s in shown)
        {
            if (_rows.Children.Count > 0)
                _rows.Children.Add(new Border { Classes = { "line" } });
            _rows.Children.Add(Row(s));
        }
        Motion.EnterCascade(_rows.Children.Where(r => r is Grid));
    }

    private Control Row(RongtaSetting s)
    {
        var text = Ui.Col(2, Ui.Text(s.Title));
        if (s.Hint.Length > 0)
            text.Children.Add(Ui.Text(s.Hint, "soft"));
        var editor = Editor(s);
        Avalonia.Automation.AutomationProperties.SetName(editor, Loc.T(s.Title));
        editor.VerticalAlignment = text.VerticalAlignment = VerticalAlignment.Center;
        var g = Ui.Columns("*,16,Auto", text, new Panel(), editor);
        g.Margin = new Thickness(0, 10);
        g.MinHeight = 48;
        return g;
    }

    private Control Editor(RongtaSetting s)
    {
        var now = Value(s);
        switch (s.Kind)
        {
            case RongtaSettingKind.Switch:
                var sw = new ToggleSwitch { IsChecked = now == s.On, OnContent = Loc.T("да"), OffContent = Loc.T("нет") };
                sw.IsCheckedChanged += (_, _) => Set(s, sw.IsChecked == true ? s.On : 1 - s.On);
                return sw;
            case RongtaSettingKind.Choice:
                var box = new ComboBox { MinWidth = 220 };
                foreach (var o in s.Options)
                    box.Items.Add(Loc.T(o.Text));
                var at = s.Options.ToList().FindIndex(o => o.Value == now);
                if (at < 0)
                    box.PlaceholderText = Loc.T("сейчас") + ": " + now; // на весах стоит то, чего нет в списке: показываем честно
                box.SelectedIndex = at;
                box.SelectionChanged += (_, _) =>
                {
                    if (box.SelectedIndex >= 0)
                        Set(s, s.Options[box.SelectedIndex].Value);
                };
                return box;
            default:
                var t = Ui.Text(now.ToString());
                t.MinWidth = 40;
                t.TextAlignment = Avalonia.Media.TextAlignment.Center;
                t.VerticalAlignment = VerticalAlignment.Center;
                void Step(int d)
                {
                    var v = Math.Clamp(Value(s) + d, s.Min, s.Max);
                    t.Text = v.ToString();
                    Set(s, v);
                }
                return Ui.Row(6, Ui.Button("−", () => Step(-1)).Tip("Меньше"), t, Ui.Button("+", () => Step(1)).Tip("Больше"));
        }
    }

    private void Set(RongtaSetting s, int v)
    {
        if (_view.Hub.Settings![s.Offset] == v)
            _changes.Remove(s.Offset);
        else
            _changes[s.Offset] = v;
        ShowBar();
    }

    private void ShowBar()
    {
        _count.Text = Loc.T("Изменено настроек") + ": " + _changes.Count;
        if (_bar.IsVisible == _changes.Count > 0)
            return;
        _bar.IsVisible = _changes.Count > 0;
        if (_bar.IsVisible)
            Motion.Enter(_bar, fromY: 14);
    }

    private async void Save()
    {
        var send = new Dictionary<int, int>(_changes);
        if (!await _view.Work(_save, "Записываю", _ => _view.Hub.SendSettingsAsync(send)))
            return;
        _changes.Clear();
        Show();
        _view.Toast("Настройки на весах");
    }
}
