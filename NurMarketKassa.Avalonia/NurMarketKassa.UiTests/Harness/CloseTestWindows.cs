using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Xunit.Sdk;

namespace NurMarketKassa.UiTests.Harness;

/// <summary>2026-12-28 (полный прогон -Phase ui рос до ~9 ГБ и вис около 3900-го теста: тесты не закрывали окна, а открытое окно держит Compositor и нативную
/// память Skia): после КАЖДОГО теста закрываются все окна, открытые за этот тест и ещё не закрытые. Между шагами одного теста ничего не трогается.
/// Подключено атрибутом сборки (AssemblyInfo.cs).</summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class CloseWindowsAfterTestAttribute : BeforeAfterTestAttribute
{
    private static readonly List<Window> Opened = new();
    private static readonly HashSet<IDisposable> ToolTips = new();
    private static readonly FieldInfo? ToolTipField = typeof(TopLevel).GetField("_tooltipService", BindingFlags.NonPublic | BindingFlags.Instance);

    [ModuleInitializer]
    internal static void Hook()
    {
        Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) =>
        {
            if (!Opened.Contains(w)) // повторный Show после Hide поднимает событие снова
                Opened.Add(w);
            if (ToolTipField?.GetValue(w) is IDisposable toolTips)
                ToolTips.Add(toolTips);
        }, RoutingStrategies.Direct | RoutingStrategies.Bubble);
        // Закрытое самим тестом окно забываем сразу: иначе этот список сам держал бы его и тесты «окно собрано сборщиком» (ClosedSectionLeakTests) были бы красными.
        Window.WindowClosedEvent.AddClassHandler<Window>((w, _) => Opened.Remove(w), RoutingStrategies.Direct | RoutingStrategies.Bubble);
    }

    public override void After(MethodInfo methodUnderTest)
    {
        // Робот окон после сценария, не сбросившего Main, складывал в свой статический список КАЖДОЕ окно всех следующих тестов — они не собирались до конца прогона.
        UiRobot.Forget();
        // 2026-12-28: тариф и режим программы от этого теста не переходят в следующий.
        TestHost.ForgetPlanState();
        // Обычные [Fact] идут вне потока интерфейса и окон не открывают.
        if (!Dispatcher.UIThread.CheckAccess())
            return;
        // Окно при закрытии может открыть новое (вопрос «Смена не закрыта» у окна кассы) — поэтому несколько проходов.
        for (var pass = 0; pass < 3 && Opened.Count > 0; pass++)
        {
            var batch = Opened.ToArray();
            Opened.Clear();
            for (var i = batch.Length - 1; i >= 0; i--)
                Close(batch[i], methodUnderTest);
            Pump(methodUnderTest);
        }

        Opened.Clear();
        StopTimers();
        DisposeToolTips();
        TestHost.ReleaseWindowViewModels();
    }

    /// <summary>Диспетчер после теста заменяется новым, и таймеры старого уже не сработают; но статическое поле-таймер программы держит старый диспетчер вместе со
    /// всем списком его таймеров (разовые отложенные действия, часы анимаций) и через них — закрытые окна. Снимаем их.</summary>
    private static void StopTimers()
    {
        var field = typeof(Dispatcher).GetField("_timers", BindingFlags.NonPublic | BindingFlags.Instance);
        if (field?.GetValue(Dispatcher.UIThread) is not List<DispatcherTimer> timers)
            return;
        foreach (var timer in timers.ToArray())
            timer.Stop();
    }

    /// <summary>Служба подсказок — своя у каждого теста, но подписана на статическое ToolTip.TipProperty и не отписывается, а помнит последний элемент
    /// с подсказкой — то есть всё его окно (цепочка LeakProbe: TipProperty → ToolTipService → Button → окно).</summary>
    private static void DisposeToolTips()
    {
        foreach (var toolTips in ToolTips)
        {
            try { toolTips.Dispose(); }
            catch (Exception ex) { Console.WriteLine($"CloseTestWindows: служба подсказок: {ex.Message}"); }
        }

        ToolTips.Clear();
    }

    private static void Close(Window window, MethodInfo test)
    {
        try
        {
            if (window.PlatformImpl is null)
                return;
            window.Close();
            // Closing отменил закрытие (несохранённое, открытая смена) — тест окончен, отвечать некому: убираем платформенное окно, Closed при этом срабатывает.
            window.PlatformImpl?.Dispose();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"CloseTestWindows: {window.GetType().Name} после {test.DeclaringType?.Name}.{test.Name}: {ex.Message}");
        }
    }

    private static void Pump(MethodInfo test)
    {
        try
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"CloseTestWindows: очередь после {test.DeclaringType?.Name}.{test.Name}: {ex.Message}");
        }
    }
}
