using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-11-28 (владелец: «а квадратные как? Изучи экраны моноблоков и других сенсорных устройств… сделай максимально адаптивным и удобным»):
// ОДИН источник правды «какой у нас экран» для кассы и программы владельца. Порог по пикселям (≤1100×800) не ловил квадратные 5:4/4:3 мониторы
// (17" 1280×1024), масштаб Windows 125–200 %, книжную ориентацию и планшеты. Профиль считается по ЭФФЕКТИВНЫМ точкам (DIP — после масштаба),
// форме МОНИТОРА (не окна: у развёрнутого окна 1024×768 из-за панели задач соотношение 1,49), ориентации и наличию сенсора.
// Исследование экранов — docs/Отчеты/Экраны моноблоков и сенсорных устройств — исследование 28.11.2026.md.
// Ничего не пишет в настройки: решение принимается на лету. Большой широкий монитор без сенсора → Wide/Normal/Standard/не сенсор — всё как раньше.

/// <summary>Класс ширины окна (DIP): Tiny ≤ 800, Compact ≤ 1100, Medium ≤ 1400, Wide.</summary>
public enum ScreenWidthClass { Tiny, Compact, Medium, Wide }

/// <summary>Класс высоты окна (DIP): Short ≤ 620 (1024×600), Low ≤ 800 (1024×768, 1366×768, 1280×800), Normal.</summary>
public enum ScreenHeightClass { Short, Low, Normal }

/// <summary>Форма монитора: Square — 4:3, 5:4, 1:1 (соотношение ≤ 1,35); Standard — 16:10, 3:2; Wide — 16:9 и шире (≥ 1,7); Portrait — книжный (высота больше ширины).</summary>
public enum ScreenShape { Square, Standard, Wide, Portrait }

/// <summary>Плотность элементов: Normal — как раньше; Touch — цели нажатия не меньше <see cref="ScreenProfile.TouchTarget"/>.</summary>
public enum ScreenDensity { Normal, Touch }

/// <summary>Компоновка «каталог / чек»: Horizontal — рядом (как раньше); Stacked — каталог над чеком; Tabs — по очереди, вкладки «Каталог / Чек».</summary>
public enum ScreenArrangement { Horizontal, Stacked, Tabs }

/// <summary>2026-11-28: профиль экрана окна. Создаётся <see cref="Compute"/> (чистая логика, тесты) или <see cref="Of"/> (по окну), следит <see cref="Track"/>.</summary>
public sealed record ScreenProfile
{
    // ---------------- пороги (DIP) ----------------
    public const double TinyMaxWidth = 800;
    public const double CompactMaxWidth = 1100;
    public const double MediumMaxWidth = 1400;
    public const double ShortMaxHeight = 620;
    public const double LowMaxHeight = 800;
    /// <summary>Соотношение сторон монитора не больше этого — «квадратный» (4:3 = 1,333; 5:4 = 1,25).</summary>
    public const double SquareMaxAspect = 1.35;
    /// <summary>Соотношение не меньше этого — широкий (16:9 = 1,78). Между — Standard (16:10 = 1,6; 3:2 = 1,5).</summary>
    public const double WideMinAspect = 1.7;
    /// <summary>Книжный: высота больше ширины на 5 % (квадрат 1:1 — не книжный).</summary>
    public const double PortraitMinRatio = 1.05;
    /// <summary>Книжный экран ниже этого — телефонный: каталог и чек по очереди (вкладки). Выше — каталог над чеком.</summary>
    public const double TabsMaxPortraitHeight = 1000;
    /// <summary>Запас на границе: уже в классе — выходим из него, только отойдя от порога на столько точек (раскладка не «прыгает» при ресайзе).</summary>
    public const double Hysteresis = 24;
    /// <summary>Наименьшая цель нажатия пальцем (DIP; ~9 мм на 15" 1024×768).</summary>
    public const double TouchTarget = 44;
    /// <summary>Наименьший кегль текста (DIP).</summary>
    public const double MinFontSize = 12;

    // ---------------- вход ----------------
    /// <summary>Клиентская область окна (или вида), DIP.</summary>
    public double Width { get; init; }
    public double Height { get; init; }
    /// <summary>Монитор, на котором окно (DIP); 0 — неизвестен (тогда форма — по окну).</summary>
    public double ScreenWidth { get; init; }
    public double ScreenHeight { get; init; }
    /// <summary>Масштаб Windows/Android (1 = 100 %).</summary>
    public double Scaling { get; init; } = 1;
    /// <summary>У аппарата есть сенсорный экран или в этом запуске было касание пальцем/пером.</summary>
    public bool HasTouch { get; init; }

    // ---------------- выход ----------------
    public ScreenWidthClass WidthClass { get; init; }
    public ScreenHeightClass HeightClass { get; init; }
    public ScreenShape Shape { get; init; }
    /// <summary>Малый экран — моноблок 15" и меньше: окно не больше 1100×800, либо узкое (Tiny), либо книжное не шире 1100.</summary>
    public bool IsSmall { get; init; }
    /// <summary>Режим «палец»: малый экран ИЛИ есть сенсор/касание. Цели ≥ 44, полосы прокрутки шире.</summary>
    public bool IsTouchMode { get; init; }
    public ScreenDensity Density => IsTouchMode ? ScreenDensity.Touch : ScreenDensity.Normal;
    public ScreenArrangement Arrangement { get; init; }
    /// <summary>Квадратный монитор с запасом высоты (1280×1024, 1280×960, 1152×864): вертикальные резервы — больше строк чека, крупнее итог и «Оплатить».</summary>
    public bool IsTallSquare => Shape == ScreenShape.Square && HeightClass == ScreenHeightClass.Normal;
    public double MinTarget => IsTouchMode ? TouchTarget : 0;

    /// <summary>Большой обычный монитор без сенсора — ничего не меняется (правила «как раньше»).</summary>
    public bool IsDefault => !IsTouchMode && Arrangement == ScreenArrangement.Horizontal && Shape != ScreenShape.Square;

    /// <summary>Классы стилей «lx-*», которые профиль выставляет на окно/вид (имена без точки). Все, кроме выставленных, снимаются.</summary>
    public static readonly string[] AllClasses =
        ["lx-tiny", "lx-narrow", "lx-medium", "lx-low", "lx-square", "lx-tall-square", "lx-wide-shape", "lx-portrait", "lx-touch", "lx-stacked", "lx-tabs"];

    public IReadOnlyList<string> CssClasses
    {
        get
        {
            var list = new List<string>(6);
            if (WidthClass == ScreenWidthClass.Tiny) list.Add("lx-tiny");
            if (WidthClass <= ScreenWidthClass.Compact) list.Add("lx-narrow");
            if (WidthClass == ScreenWidthClass.Medium) list.Add("lx-medium");
            if (HeightClass <= ScreenHeightClass.Low) list.Add("lx-low");
            if (Shape == ScreenShape.Square) list.Add("lx-square");
            if (IsTallSquare) list.Add("lx-tall-square");
            if (Shape == ScreenShape.Wide) list.Add("lx-wide-shape");
            if (Shape == ScreenShape.Portrait) list.Add("lx-portrait");
            if (IsTouchMode) list.Add("lx-touch");
            if (Arrangement == ScreenArrangement.Stacked) list.Add("lx-stacked");
            if (Arrangement == ScreenArrangement.Tabs) list.Add("lx-tabs");
            return list;
        }
    }

    public override string ToString() =>
        $"{Width:0}×{Height:0} DIP, монитор {ScreenWidth:0}×{ScreenHeight:0}, масштаб {Scaling * 100:0} %, {WidthClass}/{HeightClass}/{Shape}, "
        + $"{(IsTouchMode ? "сенсорный режим" : "обычный")}{(HasTouch ? " (сенсор)" : "")}, {Arrangement}";

    /// <summary>Чистая логика профиля. <paramref name="previous"/> — прежний профиль того же окна (запас на границах); null — первый расчёт.
    /// <paramref name="touchOverride"/> (2026-11-29, «Настройки → Экран → Сенсорный режим»): true — режим «палец» всегда, false — никогда, null — «Авто» (как раньше: малый экран или сенсор).
    /// Размер/форма/раскладка от переключателя не зависят — меняется только <see cref="IsTouchMode"/>.</summary>
    public static ScreenProfile Compute(double width, double height, double screenWidth, double screenHeight, double scaling, bool hasTouch, ScreenProfile? previous = null, bool? touchOverride = null)
    {
        if (!(width > 0) || !(height > 0))
            return previous ?? new ScreenProfile { Width = 1920, Height = 1080, WidthClass = ScreenWidthClass.Wide, HeightClass = ScreenHeightClass.Normal, Shape = ScreenShape.Wide, Arrangement = ScreenArrangement.Horizontal, Scaling = 1 };

        // Запас: порог сдвигается в сторону текущего класса (уже Compact — остаёмся им до 1100+24).
        double Up(double limit, bool inside) => inside ? limit + Hysteresis : limit;

        var wc = width <= Up(TinyMaxWidth, previous?.WidthClass == ScreenWidthClass.Tiny) ? ScreenWidthClass.Tiny
            : width <= Up(CompactMaxWidth, previous?.WidthClass <= ScreenWidthClass.Compact) ? ScreenWidthClass.Compact
            : width <= Up(MediumMaxWidth, previous?.WidthClass <= ScreenWidthClass.Medium) ? ScreenWidthClass.Medium
            : ScreenWidthClass.Wide;
        var hc = height <= Up(ShortMaxHeight, previous?.HeightClass == ScreenHeightClass.Short) ? ScreenHeightClass.Short
            : height <= Up(LowMaxHeight, previous?.HeightClass <= ScreenHeightClass.Low) ? ScreenHeightClass.Low
            : ScreenHeightClass.Normal;

        // Форма — по монитору (у окна мешают панель задач и заголовок); монитор неизвестен (Headless) — по окну.
        var sw = screenWidth > 0 && screenHeight > 0 ? screenWidth : width;
        var sh = screenWidth > 0 && screenHeight > 0 ? screenHeight : height;
        // Окно повёрнуто иначе, чем монитор (окно-«столбик» на широком мониторе), — книжная форма по окну.
        var windowPortrait = height > width * PortraitMinRatio;
        ScreenShape shape;
        if (windowPortrait || sh > sw * PortraitMinRatio)
            shape = ScreenShape.Portrait;
        else
        {
            var aspect = sw / sh;
            shape = aspect <= SquareMaxAspect ? ScreenShape.Square : aspect >= WideMinAspect ? ScreenShape.Wide : ScreenShape.Standard;
        }

        var small = (wc <= ScreenWidthClass.Compact && hc <= ScreenHeightClass.Low)
                    || wc == ScreenWidthClass.Tiny
                    || (windowPortrait && wc <= ScreenWidthClass.Compact);
        var touchMode = touchOverride ?? (small || hasTouch);

        ScreenArrangement arrangement;
        if (windowPortrait)
            arrangement = height < TabsMaxPortraitHeight ? ScreenArrangement.Tabs : ScreenArrangement.Stacked;
        else if (wc == ScreenWidthClass.Tiny)
            arrangement = ScreenArrangement.Tabs; // 800×600 и уже: каталог и чек рядом не помещаются
        else
            arrangement = ScreenArrangement.Horizontal;

        return new ScreenProfile
        {
            Width = width,
            Height = height,
            ScreenWidth = screenWidth,
            ScreenHeight = screenHeight,
            Scaling = scaling > 0 ? scaling : 1,
            HasTouch = hasTouch,
            WidthClass = wc,
            HeightClass = hc,
            Shape = shape,
            IsSmall = small,
            IsTouchMode = touchMode,
            Arrangement = arrangement,
        };
    }

    // ---------------- окружение: монитор, масштаб, сенсор ----------------

    /// <summary>Только для тестов: размер «монитора» (DIP) вместо настоящего. В программе всегда null.</summary>
    public static Size? ScreenForTests { get; set; }

    /// <summary>Только для тестов: есть ли сенсор (вместо системного определения). В программе всегда null.</summary>
    public static bool? TouchForTests { get; set; }

    /// <summary>2026-11-29 (владелец: «Windows иногда видит сенсорный экран/моноблок как мышь»): ручной выбор «Сенсорный режим» из настроек (<see cref="UserPreferences.TouchMode"/>):
    /// true — «Включён» (режим «палец» всегда), false — «Выключен» (никогда), null — «Авто» (по умолчанию: всё как раньше). На Android не действует: там всегда палец.</summary>
    public static bool? TouchOverride => OperatingSystem.IsAndroid() ? null : ParseTouchMode(UserPreferences.Instance.TouchMode);

    /// <summary>"on" → true, "off" → false, остальное (в том числе "auto") → null.</summary>
    public static bool? ParseTouchMode(string? mode) => mode switch { "on" => true, "off" => false, _ => null };

    private static bool _touchSeen;

    /// <summary>Касание пальцем/пером замечено в этом запуске (сообщает TouchFit).</summary>
    public static void NoteTouchSeen() => _touchSeen = true;

    /// <summary>Только для тестов: забыть касание.</summary>
    public static void ResetForTests()
    {
        _touchSeen = false;
        ScreenForTests = null;
        TouchForTests = null;
        DisabledForTests = false;
    }

    private static bool? _digitizer;

    /// <summary>Сенсорный экран: подменён тестом → его значение; Android → да; Windows → встроенный/внешний дигитайзер готов (GetSystemMetrics(SM_DIGITIZER)) или уже было касание.
    /// Резистивные и ИК-рамки Windows иногда видит как мышь — тогда режим включится по первому касанию (как раньше) или по малому экрану.</summary>
    public static bool HasTouchScreen
    {
        get
        {
            if (TouchForTests is { } t)
                return t;
            if (_touchSeen || OperatingSystem.IsAndroid())
                return true;
            _digitizer ??= DetectDigitizer();
            return _digitizer.Value;
        }
    }

    private static bool DetectDigitizer()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            const int SM_DIGITIZER = 94;
            const int NID_INTEGRATED_TOUCH = 0x01, NID_EXTERNAL_TOUCH = 0x02, NID_READY = 0x80;
            var v = GetSystemMetrics(SM_DIGITIZER);
            return (v & NID_READY) != 0 && (v & (NID_INTEGRATED_TOUCH | NID_EXTERNAL_TOUCH)) != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    /// <summary>Монитор окна в DIP и его масштаб. Неизвестен (Headless, окно ещё не показано) — (0, 0, 1).</summary>
    public static (double Width, double Height, double Scaling) ScreenOf(TopLevel? top)
    {
        if (ScreenForTests is { } forced)
            return (forced.Width, forced.Height, 1);
        try
        {
            var scaling = top?.RenderScaling ?? 1;
            // 2026-11-28: без явного типа Screen — на Android «Window/TopLevel/Screens» — типы оболочки (Shell), у них свой Screen.
            var screen = top is Window w ? w.Screens.ScreenFromWindow(w) ?? w.Screens.Primary : null;
            if (screen is null)
                return (0, 0, scaling);
            var s = screen.Scaling > 0 ? screen.Scaling : scaling;
            return (screen.Bounds.Width / s, screen.Bounds.Height / s, s);
        }
        catch (Exception)
        {
            return (0, 0, 1);
        }
    }

    /// <summary>Профиль для элемента (окна или вида кассы): размер — сам элемент, монитор — его окно.</summary>
    public static ScreenProfile Of(Control host, ScreenProfile? previous = null)
    {
        var top = TopLevel.GetTopLevel(host);
        var (sw, sh, scale) = ScreenOf(top);
        var size = host is TopLevel tl ? tl.ClientSize : host.Bounds.Size;
        if (DisabledForTests)
            return Compute(Math.Max(size.Width, 1600), Math.Max(size.Height, 900), 1920, 1080, 1, false); // «как до профиля»: широкий монитор без сенсора
        return Compute(size.Width, size.Height, sw, sh, scale, HasTouchScreen, previous, TouchOverride);
    }

    /// <summary>Только для тестов: профиль всегда «большой широкий монитор без сенсора» — снимок «как до правок» для сравнения. В программе всегда false.</summary>
    public static bool DisabledForTests { get; set; }

    // ---------------- слежение ----------------

    private static readonly ConditionalWeakTable<Control, Holder> Tracked = new();

    private sealed class Holder
    {
        public ScreenProfile? Profile;
        public readonly List<Action<ScreenProfile>> Handlers = new();
        public Action? Update;
    }

    /// <summary>Последний профиль, посчитанный для элемента (<see cref="Track"/>); не следили — считается сейчас.</summary>
    public static ScreenProfile Current(Control host) =>
        Tracked.TryGetValue(host, out var h) && h.Profile is { } p ? p : Of(host);

    /// <summary>Следить за профилем элемента: пересчёт при смене размера, перемещении окна на другой монитор, смене масштаба и повороте.
    /// Классы <see cref="AllClasses"/> выставляются на элемент (если <paramref name="setClasses"/>), <paramref name="changed"/> вызывается при каждой смене профиля
    /// (и сразу, если размер уже известен). Повторный вызов на тот же элемент только добавляет обработчик.</summary>
    public static void Track(Control host, Action<ScreenProfile>? changed = null, bool setClasses = true)
    {
        if (Tracked.TryGetValue(host, out var existing))
        {
            if (changed is not null)
            {
                existing.Handlers.Add(changed);
                if (existing.Profile is { } p)
                    changed(p);
            }
            return;
        }
        var holder = new Holder();
        if (changed is not null)
            holder.Handlers.Add(changed);
        Tracked.Add(host, holder);

        void Update()
        {
            var size = host is TopLevel tl ? tl.ClientSize : host.Bounds.Size;
            if (size.Width <= 0 || size.Height <= 0)
                return;
            var next = Of(host, holder.Profile);
            var old = holder.Profile;
            if (old is not null && SameClasses(old, next))
            {
                holder.Profile = next; // размер обновили, классы прежние — без событий
                return;
            }
            holder.Profile = next;
            if (setClasses)
            {
                var want = next.CssClasses;
                foreach (var c in AllClasses)
                    host.Classes.Set(c, want.Contains(c));
            }
            foreach (var h in holder.Handlers.ToArray())
                h(next);
        }

        host.SizeChanged += (_, _) => Update();
        if (host is Window window)
        {
            window.PositionChanged += (_, _) => Update(); // перетащили на другой монитор
            window.ScalingChanged += (_, _) => Update();  // поменяли масштаб Windows
        }
        else
        {
            Window? hooked = null;
            void Moved(object? s, EventArgs e) => Update();
            host.AttachedToVisualTree += (_, _) =>
            {
                if (TopLevel.GetTopLevel(host) is Window w && !ReferenceEquals(w, hooked))
                {
                    if (hooked is not null)
                    {
                        hooked.PositionChanged -= Moved;
                        hooked.ScalingChanged -= Moved;
                    }
                    hooked = w;
                    w.PositionChanged += Moved;
                    w.ScalingChanged += Moved;
                }
                Update();
            };
        }
        holder.Update = Update;
        lock (Refreshers)
        {
            Refreshers.RemoveAll(r => !r.TryGetTarget(out _));
            Refreshers.Add(new WeakReference<Control>(host));
        }
        Update();
    }

    private static readonly List<WeakReference<Control>> Refreshers = new();

    /// <summary>Пересчитать все профили (замечено первое касание: сенсорный режим включается сразу везде).</summary>
    public static void RefreshAll()
    {
        WeakReference<Control>[] list;
        lock (Refreshers)
            list = Refreshers.ToArray();
        foreach (var r in list)
            if (r.TryGetTarget(out var c) && Tracked.TryGetValue(c, out var h))
                h.Update?.Invoke();
    }

    private static bool SameClasses(ScreenProfile a, ScreenProfile b) =>
        a.WidthClass == b.WidthClass && a.HeightClass == b.HeightClass && a.Shape == b.Shape && a.IsSmall == b.IsSmall
        && a.IsTouchMode == b.IsTouchMode && a.Arrangement == b.Arrangement;
}
