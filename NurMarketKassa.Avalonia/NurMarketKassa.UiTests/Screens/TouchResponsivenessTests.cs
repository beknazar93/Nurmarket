using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using Xunit;
using Pointer = Avalonia.Input.Pointer;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-08, владелец: «Android (NurMarket владелец): сенсор откликается очень плохо».
/// (1) Порог начала прокрутки пальцем в шаблонах ScrollViewer и DataGrid поднимается с 5 до 8 точек (TouchScrollSlop) — короткое
/// касание с «дрожью» пальца остаётся нажатием, а не уходит в прокрутку.
/// (2) Отменённое системой касание (TouchCancel — без PointerReleased) больше не превращает следующее касание во «второй палец»:
/// после сброса из платформы (TouchGuard.ResetFromPlatform — Android вызывает его на ACTION_DOWN/ACTION_CANCEL) нажатие проходит.</summary>
[Collection("UiScenarios")]
public sealed class TouchResponsivenessTests
{
    private static readonly Type TouchGuardType =
        typeof(TouchScrollSlop).Assembly.GetType("NurMarketKassa.AvaloniaHost.Services.TouchGuard", throwOnError: true)!;

    private static bool _guardRegistered;

    private static void InvokeGuard(string method) =>
        TouchGuardType.GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null);

    [AvaloniaFact]
    public void ScrollViewer_and_DataGrid_get_8dp_touch_scroll_threshold()
    {
        var list = new StackPanel();
        for (var i = 0; i < 50; i++)
            list.Children.Add(new Button { Content = "Строка " + i, Height = 40 });
        var scroller = new ScrollViewer { Content = list, Height = 200 };
        var grid = new DataGrid { Height = 200, ItemsSource = Enumerable.Range(0, 50).Select(i => new { N = i }).ToList(), AutoGenerateColumns = true };
        var window = new Window { Width = 400, Height = 500, Content = new StackPanel { Children = { scroller, grid } } };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var presenters = window.GetVisualDescendants().OfType<InputElement>()
            .Where(e => e is ScrollContentPresenter || e is DataGridRowsPresenter)
            .Where(e => e.GestureRecognizers.OfType<ScrollGestureRecognizer>().Any())
            .ToList();
        presenters.Should().Contain(p => p is ScrollContentPresenter, "в шаблоне ScrollViewer есть распознаватель прокрутки пальцем");
        presenters.Should().Contain(p => p is DataGridRowsPresenter, "в шаблоне DataGrid есть распознаватель прокрутки пальцем");
        presenters.SelectMany(p => p.GestureRecognizers.OfType<ScrollGestureRecognizer>())
            .Should().OnlyContain(r => r.ScrollStartDistance < TouchScrollSlop.Distance, "по умолчанию Avalonia начинает прокрутку через 5 точек");

        foreach (var p in presenters)
            TouchScrollSlop.Apply(p).Should().BeGreaterThan(0);

        presenters.SelectMany(p => p.GestureRecognizers.OfType<ScrollGestureRecognizer>())
            .Should().OnlyContain(r => r.ScrollStartDistance == TouchScrollSlop.Distance);
        // Повторно — ничего не меняется (больший порог не уменьшается).
        presenters.Sum(p => TouchScrollSlop.Apply(p)).Should().Be(0);
        window.Close();
    }

    [AvaloniaFact]
    public void Cancelled_touch_does_not_swallow_next_tap_after_platform_reset()
    {
        if (!_guardRegistered)
        {
            InvokeGuard("Register");
            _guardRegistered = true;
        }
        var target = new Border { Width = 200, Height = 100, Background = Avalonia.Media.Brushes.Gray };
        var window = new Window { Width = 300, Height = 200, Content = target };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        InvokeGuard("ResetFromPlatform");

        // Палец 1 нажал, затем Android отменил касание (TouchCancel): PointerReleased не приходит.
        Press(window, target, new Pointer(Pointer.GetNextFreeId(), PointerType.Touch, true)).Should().BeFalse("первое касание — обычное нажатие");
        // Без сброса следующее касание считается «вторым пальцем» и глушится (так было: до 5 секунд кнопки молчали).
        Press(window, target, new Pointer(Pointer.GetNextFreeId(), PointerType.Touch, false)).Should().BeTrue("палец 1 «висит» — это второй палец");

        // Android: ACTION_CANCEL / новое ACTION_DOWN — пальцев на экране нет, сбрасываем.
        InvokeGuard("ResetFromPlatform");
        ((bool)TouchGuardType.GetProperty("IsTouchActive")!.GetValue(null)!).Should().BeFalse();
        Press(window, target, new Pointer(Pointer.GetNextFreeId(), PointerType.Touch, true)).Should().BeFalse("после сброса касание снова нажимает");

        InvokeGuard("ResetFromPlatform");
        window.Close();
    }

    // 2026-12-10 (Android, Sunmi): инерция прокрутки пальцем (TouchFling) — математика отдельно от Avalonia.
    private static readonly Type FlingType =
        typeof(TouchScrollSlop).Assembly.GetType("NurMarketKassa.AvaloniaHost.Services.TouchFling", throwOnError: true)!;

    private static (double Delta, double Velocity) FlingStep(double velocity, double dt)
    {
        var r = FlingType.GetMethod("Step", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, new object[] { velocity, dt })!;
        var t = (System.Runtime.CompilerServices.ITuple)r;
        return ((double)t[0]!, (double)t[1]!);
    }

    private static object NewTracker() => Activator.CreateInstance(FlingType.GetNestedType("Tracker")!)!;

    private static void TrackerAdd(object tracker, double t, double v) => tracker.GetType().GetMethod("Add")!.Invoke(tracker, new object[] { t, v });

    private static double? TrackerVelocity(object tracker, double now) => (double?)tracker.GetType().GetMethod("ReleaseVelocity")!.Invoke(tracker, new object[] { now });

    [Fact]
    public void Fling_decays_and_total_distance_does_not_depend_on_frame_rate()
    {
        double Distance(double dt)
        {
            double v = 2000, total = 0;
            for (var i = 0; i < 4000 && Math.Abs(v) > 25; i++)
            {
                var (d, nv) = FlingStep(v, dt);
                total += d;
                v = nv;
            }
            return total;
        }
        var at60 = Distance(1.0 / 60);
        var at30 = Distance(1.0 / 30);
        at60.Should().BeInRange(600, 760, "взмах 2000 точек/с — около 700 точек пути");
        Math.Abs(at60 - at30).Should().BeLessThan(5, "частота кадров не меняет путь");
        FlingStep(-1000, 0.016).Delta.Should().BeLessThan(0, "направление сохраняется");
        FlingStep(1000, 0).Delta.Should().Be(0);
    }

    [Fact]
    public void Fling_starts_only_after_a_real_swipe()
    {
        var swipe = NewTracker();
        for (var i = 0; i <= 6; i++)
            TrackerAdd(swipe, 10 + i * 0.016, 100 + i * 24); // 1500 точек/с
        TrackerVelocity(swipe, 10 + 6 * 0.016 + 0.01).Should().BeInRange(1400, 1600);

        var held = NewTracker();
        for (var i = 0; i <= 6; i++)
            TrackerAdd(held, 20 + i * 0.016, 100 + i * 24);
        TrackerVelocity(held, 20 + 6 * 0.016 + 0.3).Should().BeNull("палец постоял перед отпусканием — взмаха нет");

        var slow = NewTracker();
        for (var i = 0; i <= 6; i++)
            TrackerAdd(slow, 30 + i * 0.016, 100 + i * 0.5); // ~30 точек/с
        TrackerVelocity(slow, 30 + 6 * 0.016).Should().BeNull("медленная доводка инерции не даёт");

        var up = NewTracker();
        for (var i = 0; i <= 6; i++)
            TrackerAdd(up, 40 + i * 0.016, 500 - i * 400); // очень быстрый взмах в обратную сторону
        TrackerVelocity(up, 40 + 6 * 0.016).Should().Be(-6000, "потолок скорости");
        TrackerVelocity(NewTracker(), 1).Should().BeNull();
    }

    // 2026-12-10 (аудит Android, п. 1.1): касание глотается, только пока выбег заметно едет; почти остановившийся — касание считается нажатием.
    [Fact]
    public void Touch_during_fling_is_swallowed_only_while_list_visibly_moves()
    {
        bool Stops(double v) => (bool)FlingType.GetMethod("StopsTouch", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, new object[] { v })!;
        var tapThrough = (double)FlingType.GetField("TapThroughVelocity")!.GetValue(null)!;
        var stop = (double)FlingType.GetField("StopVelocity")!.GetValue(null)!;
        var tau = (double)FlingType.GetField("TimeConstant")!.GetValue(null)!;

        Stops(3000).Should().BeTrue("быстрый выбег — защита от ложных нажатий");
        Stops(-800).Should().BeTrue("направление не важно");
        Stops(tapThrough - 1).Should().BeFalse("почти остановился — нажатие проходит");
        Stops(30).Should().BeFalse();
        // Окно «глотания» от взмаха 6000 до конца выбега: доля времени, когда касание нажатием не считается, — большая часть, но без последних ~0,9 с.
        // 2026-12-11 (аудит Android 11.12, п. 1.1): порог 300 точек/с — глотается ≈ 1,0 с, последние ≈ 0,9 с — нажатие.
        var totalSeconds = tau * Math.Log(6000 / stop);
        var swallowSeconds = tau * Math.Log(6000 / tapThrough);
        tapThrough.Should().BeInRange(250, 300, "кассир жмёт товар, когда список «почти стоит» (150–300 точек/с)");
        swallowSeconds.Should().BeInRange(0.9, 1.15, "быстрый выбег глотает касание около секунды");
        (totalSeconds - swallowSeconds).Should().BeInRange(0.7, 1.0, "последние ~0,9 с выбега касание — уже нажатие");
    }

    /// <summary>Нажатие пальцем; true — TouchGuard пометил его обработанным («второй палец»).</summary>
    private static bool Press(Window window, Control target, IPointer pointer)
    {
        var args = new PointerPressedEventArgs(target, pointer, window, new Point(50, 50), 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None);
        target.RaiseEvent(args);
        return args.Handled;
    }
}
