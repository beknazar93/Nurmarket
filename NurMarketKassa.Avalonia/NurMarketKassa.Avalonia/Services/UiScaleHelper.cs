using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>
/// Общая логика применения масштаба интерфейса (Настройки → Экран → "Масштаб", 50–200%,
/// см. UserPreferences.UiScalePercent) — используется и MainWindow, и PosSettingsWindow (и
/// любым другим окном, которое захочет тот же масштаб позже), чтобы не дублировать одну и ту
/// же формулу clamp+ScaleTransform в каждом окне отдельно.
///
/// 2026-09-28, баг владельца «на квадратных экранах масштаб резко увеличивается на 160%».
/// Причин было три, и все — в этом файле или в том, когда его вызывали:
///  1. С 1.17.13 (коммит 095b677, «рабочий ползунок масштаба») значение выше 100%
///     применялось КАК ЕСТЬ, в обход проверки «влезает ли на экран». До этого такие значения
///     молча превращались в «подогнано под экран», поэтому на кассах 1024×768 ползунок
///     двигали на 120–200% («ничего не меняется») — и после обновления это значение разом
///     включилось: 130% при влезающих 78% = в 1,66 раза крупнее экрана.
///  2. Подгонка считалась один раз — в самом конце MainWindow.OnLoaded, уже после модального
///     «Касса обновлена» при первом запуске после установки. Всё это время касса стояла в
///     родных 100%: на 1024×768 с масштабом Windows 125% (819 DIP в ширину) влезает только
///     62%, 100 / 62 ≈ 1,6 — те самые «160%».
///  3. PosSettingsWindow звал Apply из конструктора, когда окна у корня ещё нет:
///     TopLevel.GetTopLevel = null → подгонка = 1.0, и окно настроек не подгонялось никогда.
/// Теперь: масштаб = min(выбор кассира, сколько влезает), в любую сторону; вызов до показа
/// окна откладывается до его появления; смена экрана или DPI пересчитывает масштаб.
/// </summary>
public static class UiScaleHelper
{
    /// <summary>Мельче — текст уже не читается даже вблизи; если макет не влезает и так,
    /// остаток доступен прокруткой, а не микроскопическим шрифтом.</summary>
    public const double MinScale = 0.5;

    /// <summary>2026-10-27, аудит В-10: на окне 1024×600 всё, кроме «Классики», сжималось до 64 % (при 125 % Windows — до 50 %): кнопки ± 17–28 px,
    /// текст ~8 px. Подгонка «под экран» теперь не уменьшает ниже 80 % — выбор кассира (ползунок) может быть и ниже, это его решение.
    /// Если макет и так не влезает, окно уже имеет прокрутку внутри списков/страниц, а не нечитаемый шрифт.</summary>
    // 2026-11-01 (контрольный аудит, Д2-02): 0,8 → 0,9. На 1024×600 кассу и оболочку владельца подгонка сжимала до 0,8–0,87, и кегль 12
    // превращался в 9,6–10,4 px, цель 40 — в 32–35 px. С 0,9 на экране ≥ 10,8 px и ≥ 36 px; потеря высоты (≈ 3–10 % макета) компенсируется
    // гибкими строками списков (чек, каталог) и классом окна "shortscreen" (плотнее чек). Экраны, где подгонка и так ≥ 0,9, не меняются.
    // Выбор кассира (ползунок «Масштаб») по-прежнему может быть ниже.
    public const double FitFloor = 0.9;

    /// <summary>Потолок ползунка (200%).</summary>
    public const double MaxScale = 2.0;

    /// <summary>Небольшой запас на непредсказуемую высоту заголовка окна/рамки/панели задач
    /// Windows, которую WorkingArea не всегда учитывает день в день одинаково.</summary>
    private const double SafetyMarginPx = 24;

    /// <summary>Что уже знаем о каждом корне масштаба: его родной размер и окно, на экран и
    /// DPI которого уже подписались (чтобы не подписываться повторно при каждом вызове).</summary>
    private sealed class RootState
    {
        public double DesignWidth;
        public double DesignHeight;
        public Window? Window;
        public bool WaitingForAttach;
        public string? LastLoggedScreen;
        /// <summary>2026-10-04: компактный вид (см. ApplyAdaptive); null — у окна его нет.</summary>
        public CompactLayoutPolicy? Compact;
        public bool? LastCompact;
        /// <summary>2026-11-29: свой нижний предел подгонки «под экран» (null — общий <see cref="FitFloor"/>).</summary>
        public double? FitFloor;
    }

    /// <summary>2026-11-29, решение владельца («а квадратные как?»): программа владельца сама «под экран» не уменьшается — на 1024×768 при 125 %,
    /// книжном 768×1024 и 1280×1024 при 125 % было 90 % (пол <see cref="FitFloor"/>), шрифт и цели мельче. Теперь пол подгонки у неё 100 %: место даёт
    /// выдвижное меню и перенос/прокрутка разделов. Выбор владельца в «Масштабе интерфейса» (UserPreferences.UiScalePercent) не меняется и действует, как раньше:
    /// поставил 80–90 % — будет 80–90 %.</summary>
    public const double OwnerFitFloor = 1.0;

    /// <summary>2026-10-04, редизайн под маленькие экраны и сенсорные моноблоки. У окна есть второй,
    /// компактный вид с меньшим «родным» размером (CompactWidth × CompactHeight). Когда обычный вид не
    /// помещается на экран в выбранном масштабе, окно переходит на компактный — и масштаб считается уже
    /// от него: на 1024×768 касса остаётся в 100%, а не уменьшается до 78% вместе с кнопками.
    /// Changed вызывается при каждом переключении вида (и при первом применении).</summary>
    public sealed record CompactLayoutPolicy(double CompactWidth, double CompactHeight, Action<bool> Changed);

    /// <summary>Обычный вид считается непомещающимся, если подгонка урезала бы его меньше, чем до
    /// 97% выбранного масштаба: на 1600×900 (не хватает 4 точек по высоте) остаётся обычный вид.</summary>
    private const double CompactTolerance = 0.97;

    private static readonly ConditionalWeakTable<LayoutTransformControl, RootState> States = new();

    /// <summary>2026-11-01, жалоба владельца (ThinkPad): окно программы владельца не знало, что масштаб посчитан заново (смена экрана/DPI,
    /// открытие окна), и не пересчитывало меню и положение раздела. Вызывается в конце каждого применения; только из потока интерфейса.</summary>
    public static event Action<LayoutTransformControl, double>? ScaleApplied;

    /// <summary>2026-11-01: выбор «Масштаб интерфейса» / «Компактный вид» изменён в настройках — окна без своей связи с настройками
    /// (программа владельца) пересчитывают масштаб сразу, пока ползунок тянут. Вызывать после записи UserPreferences.UiScalePercent.</summary>
    public static event Action? PreferenceChanged;

    public static void NotifyPreferenceChanged() => PreferenceChanged?.Invoke();

    /// <param name="designWidth">Ширина, на которую реально рассчитан макет ЭТОГО конкретного
    /// окна (обычно то же число, что и XAML Width) — у разных окон разный "родной" размер
    /// (MainWindow ~1280×840, PosSettingsWindow ~1000×820), поэтому общей константы на все
    /// окна быть не может.</param>
    /// <param name="designHeight">См. designWidth.</param>
    /// <returns>Применённый масштаб (1.0 = 100%).</returns>
    /// <param name="fitFloor">2026-11-29: свой нижний предел подгонки «под экран» (программа владельца — <see cref="OwnerFitFloor"/>); null — общий <see cref="FitFloor"/>.</param>
    public static double Apply(LayoutTransformControl transformRoot, double designWidth, double designHeight, double? fitFloor = null)
    {
        var state = States.GetValue(transformRoot, _ => new RootState());
        // Обычный вызов — окно без компактного вида (или касса переключилась на вид без него).
        state.Compact = null;
        state.LastCompact = null;
        state.FitFloor = fitFloor;
        return ApplyCore(transformRoot, state, designWidth, designHeight);
    }

    /// <summary>2026-10-04: как Apply, но у окна есть компактный вид (см. CompactLayoutPolicy):
    /// какой из двух видов показать, решается здесь же по экрану, выбранному масштабу и настройке
    /// UserPreferences.CompactLayoutMode, и пересчитывается вместе с масштабом при смене экрана/DPI.</summary>
    public static double ApplyAdaptive(
        LayoutTransformControl transformRoot,
        double designWidth,
        double designHeight,
        CompactLayoutPolicy compact)
    {
        var state = States.GetValue(transformRoot, _ => new RootState());
        state.Compact = compact;
        state.FitFloor = null; // 2026-11-29: у окон с компактным видом (касса) — общий пол
        return ApplyCore(transformRoot, state, designWidth, designHeight);
    }

    /// <summary>Нужен ли компактный вид — чистая формула, без Avalonia. "on"/"off" — выбор владельца
    /// (Настройки → Экран), иначе ("auto") — только если обычный вид в выбранном масштабе не помещается
    /// на экран и его пришлось бы заметно уменьшать.</summary>
    public static bool ShouldUseCompactLayout(
        string? mode,
        double preferredPercent,
        double availableWidthDip,
        double availableHeightDip,
        double designWidth,
        double designHeight)
    {
        if (string.Equals(mode, "on", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(mode, "off", StringComparison.OrdinalIgnoreCase))
            return false;

        var fit = ComputeFitScale(availableWidthDip, availableHeightDip, designWidth, designHeight);
        if (fit is null)
            return false; // экран ещё неизвестен — решим, когда окно окажется на нём
        var preferred = Math.Clamp(double.IsFinite(preferredPercent) ? preferredPercent : 100, 50, 200) / 100.0;
        return fit.Value < preferred * CompactTolerance;
    }

    private static double ApplyCore(LayoutTransformControl transformRoot, RootState state, double designWidth, double designHeight)
    {
        state.DesignWidth = designWidth;
        state.DesignHeight = designHeight;

        var window = TopLevel.GetTopLevel(transformRoot) as Window;
        if (window is null)
            ReapplyWhenAttached(transformRoot, state);
        else
            WatchWindow(transformRoot, state, window);

        // 2026-11-01: окно раздела, встроенное в программу владельца (Настройки), масштабирует обёртка окна владельца
        // (OwnerShellWindow.WrapSectionForScale) — своё второе уменьшение здесь удвоило бы масштаб.
        if (window is not null && FullscreenHelper.IsEmbedded(window))
        {
            transformRoot.LayoutTransform = null;
            return 1.0;
        }

        var screen = MeasureScreen(window);
        var availableWidth = screen.Width - SafetyMarginPx;
        var availableHeight = screen.Height - SafetyMarginPx;

        // 2026-10-04: компактный вид — масштаб считается от его (меньшего) родного размера.
        var fitWidth = designWidth;
        var fitHeight = designHeight;
        if (state.Compact is { } compactPolicy)
        {
            var useCompact = ShouldUseCompactLayout(
                UserPreferences.Instance.CompactLayoutMode,
                UserPreferences.Instance.UiScalePercent,
                availableWidth,
                availableHeight,
                designWidth,
                designHeight);
            if (useCompact)
            {
                fitWidth = compactPolicy.CompactWidth;
                fitHeight = compactPolicy.CompactHeight;
            }

            if (state.LastCompact != useCompact)
            {
                state.LastCompact = useCompact;
                try
                {
                    compactPolicy.Changed(useCompact);
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"Compact layout switch failed: {ex.Message}", "WARNING");
                }
            }
        }

        var scale = ComputeScale(
            UserPreferences.Instance.UiScalePercent,
            availableWidth,
            availableHeight,
            fitWidth,
            fitHeight,
            state.FitFloor ?? FitFloor);
        // 2026-10-04, Android: под экран аппарата весь вид кассы уже подогнан (ScreenFitHost), а окно шире
        // экрана уменьшается слоем окон (WindowLayerHost) — второе уменьшение здесь сделало бы окно мелким
        // (вертикальный телефон: 0,5 × 0,8). Компактный вид выбирается как обычно.
        if (OperatingSystem.IsAndroid())
            scale = 1.0;

        transformRoot.LayoutTransform = Math.Abs(scale - 1.0) < 0.001
            ? null
            : new ScaleTransform(scale, scale);

        if (window is not null && screen.IsKnown)
        {
            FitMinSizeToScreen(window, screen.Width, screen.Height);
            LogScreenOnce(state, screen, fitWidth, fitHeight, scale);
        }

        try
        {
            ScaleApplied?.Invoke(transformRoot, scale);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"UI scale: подписчик масштаба упал: {ex.Message}", "WARNING");
        }

        return scale;
    }

    /// <summary>Чистая формула масштаба — без Avalonia, чтобы её можно было проверить таблицей
    /// экранов. Выбор кассира (50–200%) — это желаемый масштаб, но не больше, чем реально
    /// помещается: родной размер окна × масштаб не должен выходить за доступную область.
    /// На свежей установке (100%) на обычном мониторе это ровно 100%, на маленьком экране —
    /// уменьшение «под экран»; увеличение работает, пока макет влезает (Full HD — до ~120%,
    /// 2560×1440 — до ~160%).</summary>
    /// <param name="preferredPercent">UserPreferences.UiScalePercent.</param>
    /// <param name="availableWidthDip">Доступная ширина в DIP (рабочая область экрана, делённая
    /// на масштаб Windows, минус запас); NaN — экран неизвестен.</param>
    /// <param name="availableHeightDip">Доступная высота в DIP; NaN — экран неизвестен.</param>
    /// <param name="designWidth">Родная ширина макета окна.</param>
    /// <param name="designHeight">Родная высота макета окна.</param>
    public static double ComputeScale(
        double preferredPercent,
        double availableWidthDip,
        double availableHeightDip,
        double designWidth,
        double designHeight,
        double fitFloor = FitFloor)
    {
        var preferred = Math.Clamp(double.IsFinite(preferredPercent) ? preferredPercent : 100, 50, 200) / 100.0;

        var fit = ComputeFitScale(availableWidthDip, availableHeightDip, designWidth, designHeight);

        // Экран не определился (окно ещё не показано, сбой платформы) — вслепую не увеличиваем:
        // крупнее 100% только тогда, когда точно известно, что это влезет. Как только окно
        // появится на экране, масштаб пересчитается (см. ReapplyWhenAttached/WatchWindow).
        if (fit is null)
            return Math.Min(preferred, 1.0);

        // 2026-11-29: пол подгонки — параметром (у программы владельца 100 %, см. OwnerFitFloor); выбор пользователя ниже пола по-прежнему главнее.
        return Math.Clamp(Math.Min(preferred, Math.Max(fit.Value, fitFloor)), MinScale, MaxScale);
    }

    /// <summary>Во сколько раз родной макет можно увеличить (&gt;1) или нужно уменьшить (&lt;1),
    /// чтобы он целиком поместился в доступную область. null — размеры неизвестны.</summary>
    public static double? ComputeFitScale(
        double availableWidthDip,
        double availableHeightDip,
        double designWidth,
        double designHeight)
    {
        if (!(designWidth > 0) || !(designHeight > 0)
            || !(availableWidthDip > 0) || !(availableHeightDip > 0)
            || !double.IsFinite(availableWidthDip) || !double.IsFinite(availableHeightDip))
            return null;

        return Math.Min(availableWidthDip / designWidth, availableHeightDip / designHeight);
    }

    /// <summary>Масштаб, который сейчас реально стоит на окне (в процентах): для страницы
    /// настроек — ползунок показывает выбор кассира, а это — что вышло на этом экране.
    /// Принимает само окно (ищет в нём корень "UiScaleTransform") или сам корень.</summary>
    public static double? GetAppliedPercent(Control? scope)
    {
        var root = scope as LayoutTransformControl
                   ?? scope?.FindControl<LayoutTransformControl>("UiScaleTransform");
        if (root is null)
            return null;

        return (root.LayoutTransform is ScaleTransform scale ? scale.ScaleX : 1.0) * 100;
    }

    private readonly record struct ScreenDip(double Width, double Height, double Scaling, int PixelWidth, int PixelHeight)
    {
        public static ScreenDip Unknown => new(double.NaN, double.NaN, double.NaN, 0, 0);

        public bool IsKnown => Width > 0 && Height > 0 && double.IsFinite(Width) && double.IsFinite(Height);
    }

    /// <summary>Рабочая область экрана ЭТОГО окна в DIP. WorkingArea — в физических пикселях,
    /// а окно меряется в DIP, поэтому делим на масштаб Windows (125%/150% и т.д.).</summary>
    private static ScreenDip MeasureScreen(Window? window)
    {
        if (window is null)
            return ScreenDip.Unknown;

        try
        {
            var screens = window.Screens;
            var screen = screens?.ScreenFromWindow(window) ?? screens?.Primary;
            if (screen is null)
                return ScreenDip.Unknown;

            var workArea = screen.WorkingArea;
            var scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
            return new ScreenDip(
                workArea.Width / scaling,
                workArea.Height / scaling,
                scaling,
                workArea.Width,
                workArea.Height);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"UI auto-fit scale detection failed: {ex.GetType().Name}", "WARNING");
            return ScreenDip.Unknown;
        }
    }

    /// <summary>Минимальный размер окна из XAML (у кассы 850×520) больше экрана 800×600 или
    /// 1024×768 при масштабе Windows 125% (819×582 DIP) — тогда окно всё равно шире экрана, и
    /// правый край кассы уходит за него, какой бы масштаб ни стоял. Минимум опускаем до
    /// экрана — только вниз, на обычных мониторах он не меняется.</summary>
    private static void FitMinSizeToScreen(Window window, double screenWidthDip, double screenHeightDip)
    {
        if (window.MinWidth > screenWidthDip)
            window.MinWidth = Math.Floor(screenWidthDip);
        if (window.MinHeight > screenHeightDip)
            window.MinHeight = Math.Floor(screenHeightDip);
    }

    /// <summary>Вызов до показа окна (из конструктора): экрана у корня ещё нет, считать не
    /// из чего. Повторяем, как только корень окажется в окне.</summary>
    private static void ReapplyWhenAttached(LayoutTransformControl transformRoot, RootState state)
    {
        if (state.WaitingForAttach)
            return;

        state.WaitingForAttach = true;

        void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
        {
            transformRoot.AttachedToVisualTree -= OnAttached;
            state.WaitingForAttach = false;
            ApplyCore(transformRoot, state, state.DesignWidth, state.DesignHeight);
        }

        transformRoot.AttachedToVisualTree += OnAttached;
    }

    /// <summary>Масштаб зависит от экрана, поэтому пересчитывается, когда окно открылось,
    /// поменялся масштаб Windows или набор/разрешение мониторов — раньше посчитанный однажды
    /// масштаб оставался от другого экрана.</summary>
    private static void WatchWindow(LayoutTransformControl transformRoot, RootState state, Window window)
    {
        if (ReferenceEquals(state.Window, window))
            return;

        state.Window = window;

        // 2026-11-11 (жалоба «частое сворачивание — кривые кнопки»): пока окно свёрнуто (в т.ч. системой, раньше чем узнала Avalonia), масштаб и
        // компактный вид не пересчитываем — экран свёрнутого окна (-32000) может определиться не тот; пересчёт — один раз после разворачивания.
        var pendingWhileMinimized = false;

        void Reapply(object? sender, EventArgs e) =>
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(state.Window, window))
                    return;
                if (WindowRestoreGuard.IsMinimizedNow(window))
                {
                    pendingWhileMinimized = true;
                    return;
                }
                ApplyCore(transformRoot, state, state.DesignWidth, state.DesignHeight);
            }, DispatcherPriority.Background);

        void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Window.WindowStateProperty && pendingWhileMinimized && window.WindowState != WindowState.Minimized)
            {
                pendingWhileMinimized = false;
                Reapply(sender, EventArgs.Empty);
            }
        }

        var screens = window.Screens;
        window.Opened += Reapply;
        window.ScalingChanged += Reapply;
        window.PropertyChanged += OnWindowPropertyChanged;
        if (screens is not null)
            screens.Changed += Reapply;

        void OnClosed(object? sender, EventArgs e)
        {
            window.Closed -= OnClosed;
            window.Opened -= Reapply;
            window.ScalingChanged -= Reapply;
            window.PropertyChanged -= OnWindowPropertyChanged;
            if (screens is not null)
                screens.Changed -= Reapply;
            if (ReferenceEquals(state.Window, window))
                state.Window = null;
        }

        window.Closed += OnClosed;
    }

    /// <summary>Одна строка в журнал на каждый новый экран — чтобы по журналу с кассы было
    /// видно разрешение, масштаб Windows и итоговый масштаб, не спрашивая владельца.</summary>
    private static readonly HashSet<string> LoggedScreensThisRun = new(StringComparer.Ordinal);

    private static void LogScreenOnce(RootState state, ScreenDip screen, double designWidth, double designHeight, double scale)
    {
        // 2026-10-04: в ключе и в строке журнала — ещё и вид (обычный/компактный).
        var layout = state.LastCompact switch { true => " compact", false => " normal", _ => "" };
        var key = $"{screen.PixelWidth}x{screen.PixelHeight}@{screen.Scaling:0.##}{layout}";
        if (key == state.LastLoggedScreen)
            return;

        state.LastLoggedScreen = key;
        // 2026-10-21 (пакет 6, п. 65): одно и то же окно (например, «Настройки кассы») при каждом открытии писало ту же
        // строку — теперь один раз за запуск на вид окна, экран и масштаб.
        var processKey = $"{state.Window?.GetType().Name}|{key}|{designWidth:0}x{designHeight:0}|{scale:0.###}";
        if (!LoggedScreensThisRun.Add(processKey))
            return;
        PosLogger.Log(
            $"UI scale: work area {screen.PixelWidth}x{screen.PixelHeight} px, Windows scale {screen.Scaling * 100:0}%, " +
            $"design {designWidth:0}x{designHeight:0}{layout}, preference {UserPreferences.Instance.UiScalePercent:0}% -> applied {scale * 100:0}%",
            "UI");
    }
}
