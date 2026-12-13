using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes; // 2026-11-28: без полного имени — на Android это тип оболочки (Shell), как в AvaloniaWindowService
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-11-28 (владелец прислал фото моноблока Tovi TQ8: 15", 1024×768, сенсор; «на таких экранах неудобно»): режим «сенсорный/малый экран» для окна кассы
/// и её диалогов. Включается по ФАКТИЧЕСКОМУ размеру окна кассы (не больше 1100×800) или когда касса увидела касание пальцем. Сохранённые настройки вида, темы
/// и масштаба не меняются и не пишутся. В режиме каждая видимая кнопка / поле / список / флажок ниже 44 точек (в «Табличной», «Профи», «Минимале», «1С» и «Карточках» — 40 и 36)
/// получает минимальную высоту 44 (и ширину 44 для квадратных кнопок): MinHeight сильнее литерала Height в разметке, поэтому разметку видов править не нужно.
/// На большом мониторе без касания ничего не меняется — решение владельца по глобальной плотности ещё не принято.
/// Мелкие значки-метки (меньше 24 точек: счётчик в углу, точка статуса) целью нажатия не считаются и не трогаются.</summary>
public static class TouchFit
{
    /// <summary>Минимальная цель нажатия пальцем, физических точек.</summary>
    public const double MinTarget = 44;

    /// <summary>Окно кассы не больше этого — моноблок/планшет (Tovi TQ8 1024×768, 1024×600, 1280×800 не входит).</summary>
    public const double SmallMaxWidth = 1100;
    public const double SmallMaxHeight = 800;

    /// <summary>2026-11-28: класс окна в сенсорном режиме (стили полос прокрутки).</summary>
    public const string TouchModeClass = "touch-mode";

    /// <summary>2026-12-11: дополнительный класс окон программы владельца в сенсорном режиме (стили, которые кассе не нужны: строки таблиц и т. п.).</summary>
    public const string OwnerTouchClass = "owner-touch";

    private static bool IsOwnerWindow(Window window) => AppMode.IsOwner || window.GetType().Name == "OwnerShellWindow";

    /// <summary>Ниже этого размера элемент — значок-метка, а не цель нажатия.</summary>
    private const double TinyBelow = 24;

    private static bool _registered;
    private static bool _touchSeen;
    /// <summary>2026-11-29: что было у элемента до «подгонки» — чтобы «Сенсорный режим → Выключен» вернул прежние размеры без перезапуска.</summary>
    private sealed record Original(double MinHeight, double MinWidth);

    private static readonly ConditionalWeakTable<Control, object> Done = new();

    /// <summary>Касание пальцем замечено в этом запуске (режим включается и на большом сенсорном мониторе).</summary>
    public static bool TouchSeen => _touchSeen;

    /// <summary>Только для тестов: сбросить признак касания и принудительное значение.</summary>
    public static void ResetForTests()
    {
        _touchSeen = false;
        ForcedForTests = null;
        OwnerForcedForTests = null;
        ScreenProfile.ResetForTests();
        _suspended = true; // подписки Register() остаются на весь процесс тестов — после теста режим выключается, чтобы не менять чужие снимки окон
    }

    private static bool _suspended;

    /// <summary>Только для тестов: окна без главного окна кассы (диалог в Headless) — режим включён/выключен принудительно. В программе всегда null.</summary>
    public static bool? ForcedForTests { get; set; }

    /// <summary>2026-12-11: то же для окон программы владельца (оболочка и разделы). В программе всегда null.</summary>
    public static bool? OwnerForcedForTests { get; set; }

    /// <summary>Чистая логика: окно такого размера — малый экран. 2026-11-28: по профилю экрана (ScreenProfile) — кроме 1100×800 и меньше ещё узкие (≤ 800)
    /// и книжные окна не шире 1100 (планшет 800×1280, монитор 768×1024 повёрнутый).</summary>
    public static bool IsSmall(double width, double height) =>
        width > 0 && height > 0 && ScreenProfile.Compute(width, height, 0, 0, 1, false).IsSmall;

    /// <summary>Режим включён для этого окна: оно (или главное окно кассы, если это диалог) малое, либо замечено касание. Программа владельца — не здесь.</summary>
    public static bool IsActive(Window? window)
    {
        if (window is null)
            return false;
        // 2026-12-11 (решение владельца): программа владельца — свой путь. Малое окно режим не включает (на 1024×640 обычного монитора вид прежний), только палец: выбор «Сенсорный режим → Включён»,
        // сенсорный экран, замеченное касание. Остальное (окна кассы) — ниже, как было.
        if (AppMode.IsOwner || window.GetType().Name == "OwnerShellWindow")
            return IsActiveForOwner(window);
        if (_suspended)
            return false;
        if (ForcedForTests is { } forced)
            return forced;
        var name = window.GetType().Name;
        if (name is "OwnerShellWindow" or "OwnKeyboardWindow" || name.Contains("CustomerDisplay", StringComparison.Ordinal) || OperatingSystem.IsAndroid()) // 2026-12-03: у клавиш свои размеры
            return false;
        // 2026-11-29 (владелец: «Windows иногда видит сенсорный экран как мышь»): ручной выбор «Настройки → Экран → Сенсорный режим» сильнее автоопределения.
        if (ScreenProfile.TouchOverride is { } manual)
            return manual;
        if (_touchSeen || ScreenProfile.HasTouchScreen)
            return true; // 2026-11-28: сенсорный экран виден системе (SM_DIGITIZER) — режим сразу, а не после первого касания
        var main = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
                   ?? MainWindowOf(window);
        if (main is null)
            return false;
        return IsSmall(main.Bounds.Width, main.Bounds.Height);
    }

    /// <summary>2026-12-11: режим «палец» для окон программы владельца (оболочка и её окна). Размер окна не учитывается — обычный монитор остаётся как был.</summary>
    private static bool IsActiveForOwner(Window window)
    {
        // Тесты: свой переключатель (общий ForcedForTests касс-тестов сюда не попадает — иначе оболочка владельца в эталонах кассы вдруг становилась «сенсорной»).
        if (OwnerForcedForTests is { } ownerForced)
            return ownerForced;
        if (!AppMode.IsOwner || _suspended) // оболочка владельца внутри процесса кассы (тесты) — обычный вид
            return false;
        var name = window.GetType().Name;
        if (name is "OwnKeyboardWindow" || name.Contains("CustomerDisplay", StringComparison.Ordinal) || OperatingSystem.IsAndroid())
            return false;
        if (ScreenProfile.TouchOverride is { } manual)
            return manual;
        return _touchSeen || ScreenProfile.HasTouchScreen;
    }

    private static Window? MainWindowOf(Window window)
    {
        var w = window;
        while (w.Owner is Window o)
            w = o;
        return w.GetType().Name == "MainWindow" ? w : null;
    }

    /// <summary>Подписка (один раз на запуск): касание пальцем и загрузка элементов окон.</summary>
    public static void Register()
    {
        _suspended = false;
        if (_registered || OperatingSystem.IsAndroid())
            return;
        _registered = true;
        InputElement.PointerPressedEvent.AddClassHandler<TopLevel>((_, e) =>
        {
            if (!_touchSeen && e.Pointer.Type is PointerType.Touch or PointerType.Pen)
            {
                _touchSeen = true;
                ScreenProfile.NoteTouchSeen();
                Avalonia.Threading.Dispatcher.UIThread.Post(ScreenProfile.RefreshAll, Avalonia.Threading.DispatcherPriority.Background);
                Avalonia.Threading.Dispatcher.UIThread.Post(RewalkOpenWindows, Avalonia.Threading.DispatcherPriority.Background);
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Control.LoadedEvent.AddClassHandler<Control>((c, _) => OnLoaded(c), RoutingStrategies.Direct);
        // 2026-12-02 (отзыв клиента: «часть кнопок мелкие, часть крупные»): элементы, ставшие видимыми позже (блок долга/рассрочки в оплате, раскрывающиеся панели, вкладки), Loaded
        // повторно не получают — подгоняем, когда они впервые получили размер (SizeChanged), если ещё не подогнаны.
        Control.SizeChangedEvent.AddClassHandler<Control>((c, _) =>
        {
            if (IsCandidate(c) && !Done.TryGetValue(c, out var _done))
                OnLoaded(c);
        }, RoutingStrategies.Direct);
        // 2026-11-29: переключатель «Сенсорный режим» — открытые окна подхватывают выбор сразу, без перезапуска.
        UserPreferences.TouchModeChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(Reapply, Avalonia.Threading.DispatcherPriority.Background);
        // 2026-11-29: Windows-касса в сенсорном режиме — порог прокрутки пальцем 8 точек (раньше только Android): палец при нажатии «плывёт» на 3–8 точек, и прокрутка «съедала» нажатие
        // (длинный чек: кнопка удаления не нажималась с первого раза).
        TouchScrollSlop.Register(p => TopLevel.GetTopLevel(p) is Window w && IsActive(w));
        Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) =>
        {
            // Размер окна кассы мог измениться (ресайз, разворачивание) — малый экран определяется заново.
            w.SizeChanged += (_, _) =>
            {
                var active = IsActive(w);
                w.Classes.Set(TouchModeClass, active);
                w.Classes.Set(OwnerTouchClass, active && IsOwnerWindow(w));
                if (active)
                    Walk(w);
            };
        });
    }

    private static void RewalkOpenWindows()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            foreach (var w in desktop.Windows.ToList())
                if (IsActive(w))
                    Walk(w);
    }

    /// <summary>2026-11-29: «Сенсорный режим» изменён в настройках: профили экрана пересчитываются, открытые окна кассы либо подгоняются под палец (Walk),
    /// либо возвращаются к прежним размерам (Release). Без перезапуска.</summary>
    public static void Reapply()
    {
        ScreenProfile.RefreshAll();
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return;
        foreach (var w in desktop.Windows.ToList())
        {
            if (IsActive(w))
                Walk(w);
            else
                Release(w);
        }
    }

    /// <summary>2026-11-29: вернуть окну прежние размеры кнопок и полей (режим «палец» выключен вручную). Порог прокрутки пальцем остаётся (8 точек вместо 5 — мышь его не использует).</summary>
    public static void Release(Window window)
    {
        window.Classes.Set(TouchModeClass, false);
        window.Classes.Set(OwnerTouchClass, false);
        foreach (var v in window.GetVisualDescendants())
        {
            if (v is Control c && IsCandidate(c) && Done.TryGetValue(c, out var o) && o is Original original)
            {
                c.MinHeight = original.MinHeight;
                c.MinWidth = original.MinWidth;
                Done.Remove(c);
            }
        }
    }

    private static void OnLoaded(Control c)
    {
        if (!IsCandidate(c))
            return;
        if (TopLevel.GetTopLevel(c) is not Window window || !IsActive(window))
            return;
        Fix(c, window);
    }

    private static bool IsCandidate(Control c) =>
        c is Button or ToggleButton or TextBox or ComboBox or CalendarDatePicker or ListBoxItem;

    /// <summary>Обойти все элементы окна (при включении режима и после изменения размера окна).</summary>
    public static void Walk(Window window)
    {
        window.Classes.Set(OwnerTouchClass, IsOwnerWindow(window));
        window.Classes.Set(TouchModeClass, true); // 2026-11-28: стили «пальца» (полосы прокрутки шире и не прячутся) — AppControlStyles «Window.touch-mode»
        foreach (var v in window.GetVisualDescendants())
        {
            if (v is Control c && IsCandidate(c))
                Fix(c, window);
            else if (v is Avalonia.Controls.Presenters.ScrollContentPresenter or DataGridRowsPresenter)
                TouchScrollSlop.Apply((InputElement)v); // 2026-11-29: что успело загрузиться до включения режима
        }
    }

    /// <summary>Масштаб интерфейса окна: LayoutTransform «подгонки под экран» уменьшает всё содержимое — цель в физических точках получается меньше.</summary>
    private static double ScaleOf(Window window)
    {
        try
        {
            var percent = UiScaleHelper.GetAppliedPercent(window);
            return percent is { } p && p >= 50 ? p / 100.0 : 1.0;
        }
        catch (InvalidOperationException)
        {
            return 1.0; // у окна нет своей области имён (диалог без корня масштаба) — масштаба нет
        }
    }

    private static void Fix(Control c, Window window)
    {
        // Части чужих шаблонов (стрелки прокрутки, крестик поля, кнопка списка ComboBox) — у них свой размер.
        if (c.TemplatedParent is not null || !c.IsEffectivelyVisible || !c.IsEffectivelyEnabled)
            return;
        var b = c.Bounds;
        if (b.Width <= 0 || b.Height <= 0)
            return;
        // Строки списков (ListBoxItem) уже высокие; трогаем только настоящие цели.
        if (c is ListBoxItem && b.Height >= MinTarget * 0.7)
            return;
        var min = Math.Ceiling(MinTarget / ScaleOf(window));
        var changed = false;
        var before = new Original(c.MinHeight, c.MinWidth); // 2026-11-29: для возврата прежних размеров (Release)
        // Голое поле ввода внутри карточки-рамки (поиск, штрихкод «Табличной»/«Карточек») бывает 18–19 точек высотой: нажимают на всю рамку, но фокус берёт само поле.
        // 2026-12-02: кнопки (✕, «?», «i») от 16 точек — тоже цель нажатия; остальные элементы — от 24, как было.
        var tiny = c is TextBox ? 14 : c is Button ? 16 : TinyBelow;
        if (b.Height < min - 0.5 && b.Height >= tiny && c.MinHeight < min)
        {
            c.MinHeight = min;
            changed = true;
        }
        // Ширина: только у «квадратных» кнопок-значков (✕, +, −, корзина); у широких кнопок и полей ширину задаёт раскладка.
        if (c is Button && b.Width < min - 0.5 && b.Width >= 16 && b.Width <= b.Height + 8 && c.MinWidth < min)
        {
            c.MinWidth = min;
            changed = true;
        }
        if (changed && !Done.TryGetValue(c, out _))
            Done.Add(c, before);
    }
}
