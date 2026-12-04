using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-03 (своя экранная клавиатура): клавиши. Для скорости: без анимаций и стилей кнопок (клавиша — рамка с подписью), каждая страница строится один раз
/// и потом только показывается, Shift меняет подписи на месте. Клавиши не берут фокус — он остаётся в поле ввода.</summary>
public sealed class OwnKeyboardView : UserControl
{
    private sealed class KeyCap : Border
    {
        public string Key = "";
        public readonly TextBlock Label = new()
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 19, TextAlignment = TextAlignment.Center,
        };
    }

    private sealed class Page
    {
        public Grid Root = null!;
        public readonly List<KeyCap> Caps = new();
    }

    private enum ShiftState { Off, Once, Lock }

    private readonly Dictionary<OwnKeyboardPage, Page> _pages = new();
    private readonly Decorator _host = new();
    private OwnKeyboardPage _letters;
    private ShiftState _shift;
    private DispatcherTimer? _repeat;

    /// <summary>Набран символ.</summary>
    public Action<string>? Typed;

    /// <summary>Нажата управляющая клавиша (стирание, ввод, стрелки).</summary>
    public Action<Key>? Pressed;

    /// <summary>Нажата «Скрыть».</summary>
    public Action? HideRequested;

    public OwnKeyboardPage CurrentPage { get; private set; }

    public OwnKeyboardView(OwnKeyboardPage letters)
    {
        _letters = letters;
        Focusable = false;
        var frame = new Border { Padding = new Thickness(6), BorderThickness = new Thickness(1), Child = _host };
        Bind(frame, Border.BackgroundProperty, "BrushPanel");
        Bind(frame, Border.BorderBrushProperty, "BrushBorder");
        Content = frame;
        Show(letters);
    }

    private static void Bind(Control c, AvaloniaProperty property, string key) => c.Bind(property, c.GetResourceObservable(key));

    /// <summary>Числовое поле — цифровая страница; обычное — буквы выбранного языка.</summary>
    public void SetNumeric(bool numeric)
    {
        if (numeric)
            Show(OwnKeyboardPage.Digits);
        else if (CurrentPage == OwnKeyboardPage.Digits)
            Show(_letters);
    }

    public void Show(OwnKeyboardPage page)
    {
        StopRepeat();
        if (!_pages.TryGetValue(page, out var built))
            _pages[page] = built = Build(page);
        CurrentPage = page;
        if (page is OwnKeyboardPage.Russian or OwnKeyboardPage.Kyrgyz or OwnKeyboardPage.English)
            _letters = page;
        _host.Child = built.Root;
        Relabel(built);
    }

    private Page Build(OwnKeyboardPage page)
    {
        var rows = OwnKeyboardLayout.Rows(page);
        var result = new Page { Root = new Grid { RowDefinitions = new RowDefinitions(string.Join(",", rows.Select(_ => "*"))) } };
        if (page == OwnKeyboardPage.Digits)
        {
            result.Root.MaxWidth = 460;
            result.Root.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        for (var r = 0; r < rows.Count; r++)
        {
            var row = new Grid();
            for (var i = 0; i < rows[r].Count; i++)
            {
                var (key, width) = rows[r][i];
                row.ColumnDefinitions.Add(new ColumnDefinition(width, GridUnitType.Star));
                var cap = Cap(key);
                Grid.SetColumn(cap, i);
                row.Children.Add(cap);
                result.Caps.Add(cap);
            }
            Grid.SetRow(row, r);
            result.Root.Children.Add(row);
        }
        return result;
    }

    private KeyCap Cap(string key)
    {
        var cap = new KeyCap { Key = key, Margin = new Thickness(2), CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1), Focusable = false };
        cap.Child = cap.Label;
        Bind(cap, Border.BackgroundProperty, key.Length > 1 && key != OwnKeyboardLayout.Space ? "BrushPanel" : "BrushPanelElevated");
        Bind(cap, Border.BorderBrushProperty, "BrushBorder");
        Bind(cap.Label, TextBlock.ForegroundProperty, "BrushText");
        AutomationProperties.SetName(cap, KeyName(key));
        cap.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            cap.Opacity = 0.55;
            Tap(cap.Key);
            if (cap.Key is OwnKeyboardLayout.Back or OwnKeyboardLayout.Left or OwnKeyboardLayout.Right)
                StartRepeat(cap.Key);
        };
        cap.PointerReleased += (_, e) => { e.Handled = true; cap.Opacity = 1; StopRepeat(); };
        cap.PointerCaptureLost += (_, _) => { cap.Opacity = 1; StopRepeat(); };
        return cap;
    }

    /// <summary>Нажатие клавиши (то же, что касание).</summary>
    public void Tap(string key)
    {
        switch (key)
        {
            case OwnKeyboardLayout.Shift:
                _shift = _shift switch { ShiftState.Off => ShiftState.Once, ShiftState.Once => ShiftState.Lock, _ => ShiftState.Off };
                Relabel(_pages[CurrentPage]);
                break;
            case OwnKeyboardLayout.Back:
                Pressed?.Invoke(Avalonia.Input.Key.Back);
                break;
            case OwnKeyboardLayout.Enter:
                Pressed?.Invoke(Avalonia.Input.Key.Enter);
                break;
            case OwnKeyboardLayout.Left:
                Pressed?.Invoke(Avalonia.Input.Key.Left);
                break;
            case OwnKeyboardLayout.Right:
                Pressed?.Invoke(Avalonia.Input.Key.Right);
                break;
            case OwnKeyboardLayout.Space:
                Typed?.Invoke(" ");
                break;
            case OwnKeyboardLayout.Language:
                Show(OwnKeyboardLayout.NextLanguage(_letters));
                break;
            case OwnKeyboardLayout.Symbols:
                Show(OwnKeyboardPage.Symbols);
                break;
            case OwnKeyboardLayout.Letters:
                Show(_letters);
                break;
            case OwnKeyboardLayout.Hide:
                HideRequested?.Invoke();
                break;
            default:
                Typed?.Invoke(_shift == ShiftState.Off ? key : key.ToUpperInvariant());
                if (_shift == ShiftState.Once)
                {
                    _shift = ShiftState.Off;
                    Relabel(_pages[CurrentPage]);
                }
                break;
        }
    }

    /// <summary>Подписи клавиш по Shift и языку — меняется только текст.</summary>
    private void Relabel(Page page)
    {
        foreach (var cap in page.Caps)
        {
            var text = cap.Key switch
            {
                OwnKeyboardLayout.Shift => _shift == ShiftState.Lock ? "⇪" : _shift == ShiftState.Once ? "⬆" : "⇧",
                OwnKeyboardLayout.Back => "⌫",
                OwnKeyboardLayout.Enter => "⏎",
                OwnKeyboardLayout.Space => "",
                OwnKeyboardLayout.Language => _letters switch { OwnKeyboardPage.Kyrgyz => "КЫР", OwnKeyboardPage.English => "ENG", _ => "РУС" },
                OwnKeyboardLayout.Symbols => "123 #+",
                OwnKeyboardLayout.Letters => _letters == OwnKeyboardPage.English ? "ABC" : "АБВ",
                OwnKeyboardLayout.Left => "◀",
                OwnKeyboardLayout.Right => "▶",
                OwnKeyboardLayout.Hide => "✕",
                var ch => _shift == ShiftState.Off ? ch : ch.ToUpperInvariant(),
            };
            if (cap.Label.Text != text)
                cap.Label.Text = text;
        }
    }

    private static string KeyName(string key) => key switch
    {
        OwnKeyboardLayout.Shift => "Shift",
        OwnKeyboardLayout.Back => Tr.T("Стереть", "Өчүрүү", "Backspace", "Sil", "O'chirish"),
        OwnKeyboardLayout.Enter => Tr.T("Ввод", "Киргизүү", "Enter", "Giriş", "Kiritish"),
        OwnKeyboardLayout.Space => Tr.T("Пробел", "Боштук", "Space", "Boşluk", "Bo'sh joy"),
        OwnKeyboardLayout.Language => Tr.T("Сменить язык", "Тилди алмаштыруу", "Switch language", "Dili değiştir", "Tilni almashtirish"),
        OwnKeyboardLayout.Symbols => Tr.T("Цифры и знаки", "Цифралар жана белгилер", "Digits and symbols", "Rakamlar ve simgeler", "Raqamlar va belgilar"),
        OwnKeyboardLayout.Letters => Tr.T("Буквы", "Тамгалар", "Letters", "Harfler", "Harflar"),
        OwnKeyboardLayout.Left => Tr.T("Курсор влево", "Курсор солго", "Cursor left", "İmleç sola", "Kursor chapga"),
        OwnKeyboardLayout.Right => Tr.T("Курсор вправо", "Курсор оңго", "Cursor right", "İmleç sağa", "Kursor o'ngga"),
        OwnKeyboardLayout.Hide => Tr.T("Скрыть клавиатуру", "Клавиатураны жашыруу", "Hide the keyboard", "Klavyeyi gizle", "Klaviaturani yashirish"),
        _ => key,
    };

    private void StartRepeat(string key)
    {
        StopRepeat();
        var ticks = 0;
        _repeat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _repeat.Tick += (_, _) =>
        {
            if (ticks++ == 0)
                _repeat!.Interval = TimeSpan.FromMilliseconds(60);
            Tap(key);
            if (ticks > 200)
                StopRepeat(); // палец «залип» — не стираем бесконечно
        };
        _repeat.Start();
    }

    /// <summary>Остановить автоповтор (отпустили, спрятали клавиатуру).</summary>
    public void StopRepeat()
    {
        _repeat?.Stop();
        _repeat = null;
    }
}
