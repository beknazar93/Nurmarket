using System.Numerics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;

namespace Rongta.Editor;

/// <summary>Все анимации редактора. Правила:
/// 1) двигаем только положение на экране и прозрачность, никогда Margin, Width и размытие: они заставляют пересчитывать весь экран;
/// 2) играет видеопоток (Composition), поэтому занятая программа анимацию не дёргает;
/// 3) уходит быстрее, чем приходит; 4) на слабом устройстве анимаций нет совсем.</summary>
public static class Motion
{
    /// <summary>Один раз при запуске кассы: Motion.ReduceMotion = () => ModalMotion.ReduceMotion;</summary>
    public static Func<bool> ReduceMotion { get; set; } = () => false;

    public static readonly TimeSpan Quick = TimeSpan.FromMilliseconds(120);
    public static readonly TimeSpan Standard = TimeSpan.FromMilliseconds(220);

    /// <summary>Быстрый старт, мягкая остановка: для всего, что появляется.</summary>
    public static readonly Easing Arrive = new SplineEasing(0.2, 0, 0, 1);
    /// <summary>Мягкий старт, быстрый уход.</summary>
    public static readonly Easing Leave = new SplineEasing(0.3, 0, 1, 1);

    /// <summary>Элемент приезжает на своё место. Вызывать, когда он уже на экране.</summary>
    public static void Enter(Control control, double fromX = 0, double fromY = 10, TimeSpan delay = default)
    {
        if (ReduceMotion())
            return;
        // Место элемента известно только после раскладки.
        Dispatcher.UIThread.Post(() =>
        {
            if (ElementComposition.GetElementVisual(control) is not { } visual)
                return;
            var c = visual.Compositor;
            var home = visual.Offset;
            var move = c.CreateVector3DKeyFrameAnimation();
            move.Duration = Standard;
            move.DelayTime = delay;
            move.DelayBehavior = Avalonia.Rendering.Composition.Animations.AnimationDelayBehavior.SetInitialValueBeforeDelay;
            move.InsertKeyFrame(0, new Vector3D(home.X + fromX, home.Y + fromY, home.Z), Arrive);
            move.InsertKeyFrame(1, home, Arrive);
            var fade = c.CreateScalarKeyFrameAnimation();
            fade.Duration = Standard;
            fade.DelayTime = delay;
            fade.DelayBehavior = Avalonia.Rendering.Composition.Animations.AnimationDelayBehavior.SetInitialValueBeforeDelay;
            fade.InsertKeyFrame(0, 0, Arrive);
            fade.InsertKeyFrame(1, (float)control.Opacity, Arrive);
            visual.StartAnimation("Offset", move);
            visual.StartAnimation("Opacity", fade);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Элементы приходят друг за другом. Только первые восемь: дальше глаз не следит, а слабая касса уже тормозит.</summary>
    public static void EnterCascade(IEnumerable<Control> controls, int max = 8)
    {
        var i = 0;
        foreach (var c in controls.Take(max))
            Enter(c, delay: TimeSpan.FromMilliseconds(25 * i++));
    }

    /// <summary>Уход: вдвое быстрее прихода.</summary>
    public static async Task LeaveAsync(Control control)
    {
        if (ReduceMotion() || ElementComposition.GetElementVisual(control) is not { } visual)
            return;
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.Duration = Quick;
        fade.InsertKeyFrame(0, (float)control.Opacity, Leave);
        fade.InsertKeyFrame(1, 0, Leave);
        visual.StartAnimation("Opacity", fade);
        await Task.Delay(Quick);
    }

    /// <summary>После LeaveAsync элемент остаётся прозрачным. Если его показывают снова без Enter, верните видимость.</summary>
    public static void Reset(Control control)
    {
        if (ElementComposition.GetElementVisual(control) is { } visual)
            visual.Opacity = (float)control.Opacity;
    }

    /// <summary>«Нет»: поле с ошибкой коротко качается.</summary>
    public static void Shake(Control control)
    {
        if (ReduceMotion() || ElementComposition.GetElementVisual(control) is not { } visual)
            return;
        var home = visual.Offset;
        var a = visual.Compositor.CreateVector3DKeyFrameAnimation();
        a.Duration = TimeSpan.FromMilliseconds(320);
        float[] at = { 0, 0.2f, 0.45f, 0.7f, 1 };
        double[] dx = { 0, -8, 7, -4, 0 };
        for (var i = 0; i < at.Length; i++)
            a.InsertKeyFrame(at[i], new Vector3D(home.X + dx[i], home.Y, home.Z));
        visual.StartAnimation("Offset", a);
    }
}

/// <summary>Много событий подряд, одно обновление экрана. Для поиска по мере набора и хода отправки.</summary>
public sealed class Coalescer
{
    private readonly DispatcherTimer _timer;

    public Coalescer(TimeSpan pause, Action action)
    {
        _timer = new DispatcherTimer { Interval = pause };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            action();
        };
    }

    /// <summary>Каждый вызов откладывает действие: сработает один раз, когда события стихнут.</summary>
    public void Touch()
    {
        _timer.Stop();
        _timer.Start();
    }
}
