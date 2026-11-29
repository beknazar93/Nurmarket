using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-11-28: класс экрана по ФАКТИЧЕСКОМУ размеру окна (а не по сохранённым настройкам).</summary>
public enum ScreenClass
{
    /// <summary>Моноблок и планшет: Tovi TQ8 15" (1024×768), 1024×600, 1280×800 в «Compact» не входит. Окно не шире <see cref="ScreenClasses.CompactMaxWidth"/> точек.</summary>
    Compact,

    /// <summary>Обычный монитор: ничего не меняется.</summary>
    Regular,
}

/// <summary>2026-11-28 (владелец прислал фото сенсорного моноблока Tovi TQ8 1024×768 с программой владельца: «на таких экранах неудобно»): общий брейкпоинт программы владельца
/// и окон её разделов. Решение принимается на лету по размеру окна и НИЧЕГО не пишет в настройки: пользовательские «меню свёрнуто/развёрнуто», масштаб, вид и тема не затрагиваются.
/// Окно (оболочка владельца и каждый раздел) получает классы <see cref="CompactClass"/> («screen-compact», окно не шире 1100 точек) и <see cref="ShortClass"/> («screen-short», не выше 800 точек),
/// по ним в разметке и коде включается плотная раскладка (<c>Window.screen-compact …</c>); имена не «compact»/«short» — они уже заняты окнами кассы и настроек. Порог переключения с запасом (гистерезис) — раскладка не «прыгает» на границе при ресайзе.</summary>
public static class ScreenClasses
{
    /// <summary>Окно не шире этого (точек) — класс «Compact». 1024×768 и 1024×600 — да; 1280×720 и 1366×768 — нет.</summary>
    public const double CompactMaxWidth = 1100;

    /// <summary>Окно не выше этого (точек) — класс «short» (низкий экран: 1024×768, 1024×600, 1280×720).</summary>
    public const double ShortMaxHeight = 800;

    /// <summary>Запас на границе: уже перешли в класс — возвращаемся в обычный только при выходе за порог на столько.</summary>
    public const double Hysteresis = 24;

    /// <summary>«Родной» размер макета программы владельца (точек), по которому <see cref="UiScaleHelper"/> подгоняет масштаб под экран. 2026-11-28: ширина 1180 → 980 — на экране 1024×768
    /// (Tovi TQ8, рабочая область 1000 точек) подгонка давала 0,85 → пол 0,9: весь интерфейс на 10 % мельче (шрифт 13,5 → 12,2, цель 44 → 40). Теперь на таких экранах масштаб 100 %,
    /// на широких экранах (1280 и шире) ничего не меняется — там ограничивает выбор владельца (100 %).</summary>
    public const double OwnerDesignWidth = 980;
    public const double OwnerDesignHeight = 640;

    public const string CompactClass = "screen-compact";
    public const string ShortClass = "screen-short";

    /// <summary>Класс по ширине окна. <paramref name="current"/> — прежний класс (для запаса на границе); null — первый расчёт.</summary>
    public static ScreenClass OfWidth(double width, ScreenClass? current = null)
    {
        if (!(width > 0))
            return current ?? ScreenClass.Regular;
        var limit = CompactMaxWidth + (current == ScreenClass.Compact ? Hysteresis : 0);
        return width <= limit ? ScreenClass.Compact : ScreenClass.Regular;
    }

    public static bool IsCompactWidth(double width) => OfWidth(width) == ScreenClass.Compact;

    /// <summary>Низкое окно (по высоте). <paramref name="current"/> — прежнее значение (запас на границе).</summary>
    public static bool IsShortHeight(double height, bool current = false)
    {
        if (!(height > 0))
            return current;
        return height <= ShortMaxHeight + (current ? Hysteresis : 0);
    }

    /// <summary>Выставляет на элемент (окно) классы «compact» и «short» по его размеру и следит за размером. Вызывать один раз на элемент; повторный вызов безопасен.
    /// <paramref name="changed"/> вызывается при каждой смене класса (и при первом расчёте).</summary>
    public static void Track(Control host, Action<ScreenClass, bool>? changed = null)
    {
        if (States.TryGetValue(host, out _))
            return;
        var state = new TrackState();
        States.Add(host, state);
        void Apply(Size size)
        {
            var cls = OfWidth(size.Width, state.Class);
            var tall = IsShortHeight(size.Height, state.Short);
            if (state.Class == cls && state.Short == tall)
                return;
            state.Class = cls;
            state.Short = tall;
            host.Classes.Set(CompactClass, cls == ScreenClass.Compact);
            host.Classes.Set(ShortClass, tall);
            if (cls == ScreenClass.Compact && host is Window w && FitsTargets(w))
                FitTargets(w); // окно стало компактным уже после показа — подогнать цели нажатия
            changed?.Invoke(cls, tall);
        }
        RegisterFit();
        host.SizeChanged += (_, e) => Apply(e.NewSize);
        if (host.Bounds.Width > 0)
            Apply(host.Bounds.Size);
    }

    /// <summary>Сейчас на элементе выставлен класс «compact».</summary>
    public static bool IsCompact(Control host) => host.Classes.Contains(CompactClass);

    /// <summary>Сейчас на элементе выставлен класс «short».</summary>
    public static bool IsShort(Control host) => host.Classes.Contains(ShortClass);

    // ------------------------------------------------------------------ цели нажатия на сенсорном экране

    /// <summary>Наименьшая высота кнопки, поля и флажка в компактном окне (логических точек макета).</summary>
    public const double MinTarget = 40;

    /// <summary>Ниже этого размера элемент — значок-метка, а не цель нажатия.</summary>
    private const double TinyBelow = 24;

    private static bool _fitRegistered;

    private static void RegisterFit()
    {
        if (_fitRegistered || OperatingSystem.IsAndroid())
            return;
        _fitRegistered = true;
        Control.LoadedEvent.AddClassHandler<Control>((c, _) =>
        {
            if (IsTarget(c) && TopLevel.GetTopLevel(c) is Window w && FitsTargets(w))
                FitOne(c, w);
        }, RoutingStrategies.Direct);
    }

    /// <summary>Подгонка целей — только окну с классом «screen-compact» и не оболочке владельца: у её рейки своя подгонка плотности по высоте (ApplyRailDensity).</summary>
    private static bool FitsTargets(Window w) => IsCompact(w) && w.GetType().Name != "OwnerShellWindow";

    private static bool IsTarget(Control c) => c is Button or ToggleButton or TextBox or ComboBox or CheckBox or RadioButton or NumericUpDown;

    /// <summary>Обойти окно: каждая видимая кнопка / поле / список / флажок ниже <see cref="MinTarget"/> получает MinHeight (MinHeight сильнее литерала Height в разметке — разметку править не нужно).
    /// Части шаблонов (стрелки поля числа, кнопка списка) и значки-метки не трогаются. Высота — в логических точках макета.</summary>
    public static void FitTargets(Window window)
    {
        foreach (var v in window.GetVisualDescendants())
            if (v is Control c && IsTarget(c))
                FitOne(c, window);
    }

    private static readonly ConditionalWeakTable<Control, object> Watched = new();

    private static void Watch(Control c)
    {
        if (Watched.TryGetValue(c, out _))
            return;
        Watched.Add(c, new object());
        c.SizeChanged += (_, _) =>
        {
            if (TopLevel.GetTopLevel(c) is Window w && FitsTargets(w))
                FitOne(c, w);
        };
    }

    private static readonly ConditionalWeakTable<Control, object> WatchedEnabled = new();

    private static void WatchEnabled(Control c)
    {
        if (WatchedEnabled.TryGetValue(c, out _))
            return;
        WatchedEnabled.Add(c, new object());
        c.PropertyChanged += (_, e) =>
        {
            if (e.Property == InputElement.IsEffectivelyEnabledProperty && c.IsEffectivelyEnabled && TopLevel.GetTopLevel(c) is Window w && FitsTargets(w))
                FitOne(c, w);
        };
    }

    private static void FitOne(Control c, Window window)
    {
        if (c.TemplatedParent is not null)
            return;
        if (!c.IsEffectivelyEnabled)
        {
            WatchEnabled(c); // недоступный элемент целью нажатия не считается; станет доступным (раздел загрузился) — подогнать
            return;
        }
        var h = c.Bounds.Height;
        if (!c.IsEffectivelyVisible || h <= 0)
        {
            Watch(c); // элемент ещё не показан (другая вкладка, свёрнутый блок) — подогнать, когда получит размер
            return;
        }
        if (h < TinyBelow)
            return;
        var min = MinTarget; // логических точек: при масштабе 100 % это 40 физических, при 90 % (выбор владельца) — 36, как требует «Д-12»
        if (h < min - 0.5 && c.MinHeight < min)
        {
            c.MinHeight = min;
        }
    }

    private sealed class TrackState
    {
        public ScreenClass? Class;
        public bool Short;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, TrackState> States = new();
}
