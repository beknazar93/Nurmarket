using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Threading;
using Rongta.Scales;

namespace Rongta.Editor;

/// <summary>Готовый экран весов. Вставляется в любое окно кассы:
/// Content = new RongtaEditorView(new RongtaEditorOptions { ... });</summary>
public sealed class RongtaEditorView : UserControl
{
    private readonly Grid _root = new();
    private readonly ContentControl _page = new();
    private readonly Ellipse _dot = new() { Width = 10, Height = 10, Classes = { "dot" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _state = Ui.Text("Весы не выбраны");
    private readonly StackPanel _tabs;
    private readonly Panel _toastHost = new() { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Control[] _pages;
    private CancellationTokenSource? _toastStop;
    private bool _started;

    public RongtaEditorView() : this(new RongtaEditorOptions()) { }

    public RongtaEditorView(RongtaEditorOptions options)
    {
        Styles.Add(new StyleInclude(new Uri("avares://Rongta.Editor")) { Source = new Uri("avares://Rongta.Editor/EditorStyles.axaml") });
        Hub = new ScaleHub(options);
        _pages = new Control[] { new ScalesPage(this), new LabelPage(this), new GoodsPage(this), new SettingsPage(this) };
        string[] names = { "Весы", "Этикетка", "Товары", "Настройки" };
        _tabs = Ui.Row(4, names.Select((n, i) => (Control)Ui.Button(n, () => Open(i), "tab")).ToArray());
        var link = Ui.Row(8, _dot, _state);
        link.VerticalAlignment = VerticalAlignment.Center;
        var top = Ui.Columns("*,Auto", _tabs, link);
        top.Margin = new Thickness(0, 0, 0, 12);
        var body = Ui.Rows("Auto,*", top, _page);
        body.Margin = new Thickness(16);
        _root.Children.Add(body);
        _root.Children.Add(_toastHost);
        Content = _root;
        Hub.OnlineChanged += () => Dispatcher.UIThread.Post(ShowState);
        Hub.Loaded += () => Dispatcher.UIThread.Post(ShowState);
        Open(0);
    }

    public ScaleHub Hub { get; }
    internal LabelPage Label => (LabelPage)_pages[1];

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_started)
            return;
        _started = true;
        // Прошлые весы подключаем сами, молча: если их нет, человек увидит это на странице «Весы».
        if (IPAddress.TryParse(Hub.LastAddress, out var ip))
            _ = QuietConnect(new IPEndPoint(ip, RongtaWire.Port));
    }

    private async Task QuietConnect(IPEndPoint at)
    {
        try
        {
            await Task.Run(() => Hub.ConnectAsync(at));
        }
        catch (RongtaException)
        {
            ShowState();
        }
    }

    public void Open(int page)
    {
        for (var i = 0; i < _tabs.Children.Count; i++)
            _tabs.Children[i].Classes.Set("sel", i == page);
        if (_page.Content == _pages[page])
            return;
        _page.Content = _pages[page];
        Motion.Enter(_pages[page], fromY: 8);
    }

    private void ShowState()
    {
        _dot.Classes.Set("on", Hub.Online);
        _dot.Classes.Set("off", Hub.Device is not null && !Hub.Online);
        _state.Text = Hub.Device is null ? Loc.T("Весы не выбраны") : Hub.Online ? Loc.T("На связи") + ": " + Hub.Device.Address.Address : Loc.T("Весы не отвечают");
    }

    // ---------- долгая работа ----------

    /// <summary>Сеть и расчёты идут в фоне, кнопка занята, ошибка показывается словами. Возвращает, получилось ли.</summary>
    internal async Task<bool> Work(Button button, string busy, Func<IProgress<double>, Task> work)
    {
        if (!button.IsEnabled)
            return false;
        var old = button.Content;
        var bar = new ProgressBar { Width = 90, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, IsIndeterminate = true };
        button.IsEnabled = false;
        button.Content = Ui.Row(10, new TextBlock { Text = Loc.T(busy), VerticalAlignment = VerticalAlignment.Center }, bar);
        var shown = 0.0;
        var progress = new Progress<double>(v =>
        {
            // Весы отвечают сотни раз в секунду. Экрану хватит шага в два процента.
            if (v < 1 && v - shown < 0.02)
                return;
            shown = v;
            bar.IsIndeterminate = false;
            bar.Value = v;
        });
        try
        {
            await Task.Run(() => work(progress));
            return true;
        }
        catch (Exception e) when (e is RongtaException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Motion.Shake(button);
            await Ask("Не получилось", e is RongtaOfflineException
                ? "Весы не отвечают. Проверьте, что они включены и кабель вставлен, потом нажмите ещё раз."
                : e.Message, "Понятно");
            return false;
        }
        finally
        {
            button.Content = old;
            button.IsEnabled = true;
        }
    }

    // ---------- сообщения ----------

    internal async void Toast(string text, string? action = null, Action? act = null)
    {
        _toastStop?.Cancel();
        var stop = _toastStop = new CancellationTokenSource();
        _toastHost.Children.Clear();
        var t = new TextBlock { Text = Loc.T(text), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
        var row = Ui.Row(14, t);
        if (action is not null && act is not null)
            row.Children.Add(Ui.Button(action, () =>
            {
                stop.Cancel();
                _toastHost.Children.Clear();
                act();
            }));
        var box = new Border { Child = row, Classes = { "toast" } };
        _toastHost.Children.Add(box);
        Motion.Enter(box, fromY: -16);
        try
        {
            await Task.Delay(action is null ? 4500 : 9000, stop.Token);
            await Motion.LeaveAsync(box);
            _toastHost.Children.Remove(box);
        }
        catch (OperationCanceledException)
        {
            // пришло следующее сообщение
        }
    }

    /// <summary>Окно поверх редактора, а не отдельное окно Windows. Фон затемняется сразу и без размытия. Возвращает номер кнопки, -1 = закрыли.</summary>
    internal Task<int> Ask(string title, string text, params string[] buttons) => Ask(title, Ui.Text(text), 460, buttons);

    internal async Task<int> Ask(string title, Control body, double width, params string[] buttons)
    {
        var done = new TaskCompletionSource<int>();
        var acts = Ui.Row(8);
        acts.HorizontalAlignment = HorizontalAlignment.Right;
        for (var i = 0; i < buttons.Length; i++)
        {
            var n = i;
            acts.Children.Add(Ui.Button(buttons[i], () => done.TrySetResult(n), i == buttons.Length - 1 ? "go" : ""));
        }
        var content = Ui.Rows("Auto,*,Auto", Ui.Text(title, "title"), Ui.Scroll(body), acts);
        ((Control)content.Children[1]).Margin = new Thickness(0, 12, 0, 16);
        var card = Ui.Panel(content);
        card.Padding = new Thickness(22);
        card.MaxWidth = width;
        card.Margin = new Thickness(24);
        card.VerticalAlignment = VerticalAlignment.Center;
        var shade = new Panel { Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), Children = { card } };
        shade.PointerPressed += (_, e) =>
        {
            if (e.Source == shade)
                done.TrySetResult(-1);
        };
        KeyboardNavigation.SetTabNavigation(shade, KeyboardNavigationMode.Cycle);
        shade.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;
            e.Handled = true;
            done.TrySetResult(-1);
        };
        var before = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        _root.Children.Add(shade);
        Motion.Enter(card, fromY: 14);
        Dispatcher.UIThread.Post(() => acts.Children[^1].Focus(), DispatcherPriority.Loaded);
        var answer = await done.Task;
        shade.IsHitTestVisible = false;
        await Motion.LeaveAsync(shade);
        _root.Children.Remove(shade);
        before?.Focus();
        return answer;
    }
}
