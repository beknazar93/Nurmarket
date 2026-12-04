using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-03 (клиент: «касса не отвечает 2–3 минуты», причины в журнале не было): что записать о подвисании. Всё дёшево: четыре раза в секунду — счётчики сборщика и три
/// вызова Windows; список потоков читается только когда интерфейс молчит дольше 5 с (один раз на подвисание).</summary>
public static partial class DeviceDiagnostics
{
    /// <summary>Молчание интерфейса, после которого пишем строку, не дожидаясь, пока он оживёт (Windows с 5 с пишет «Не отвечает»).</summary>
    public const long OngoingReportAfterMs = 5000;

    /// <summary>Счётчики процесса на момент такта сторожа (время — накопленное, мс).</summary>
    public readonly record struct StallSample(int Gen0, int Gen1, int Gen2, double GcPauseMs, double ProcessCpuMs, double UiCpuMs, uint PageFaults);

    private sealed record Beat(long Tick, StallSample Sample);

    private static volatile Beat? _beat;
    private static Beat? _reportedBeat;
    private static Timer? _watchdog;
    private static long _watchTick;
    private static int _uiThreadId;
    private static volatile string _lastPlace = "поля ещё не выбирали";

    /// <summary>Чистое правило: писать ли строку о подвисании, которое ещё идёт.</summary>
    public static bool ShouldReportOngoing(long silentMs, bool alreadyReported) => !alreadyReported && silentMs >= OngoingReportAfterMs;

    /// <summary>Часть строки о подвисании: что изменилось между двумя замерами (чистая функция — тесты).</summary>
    public static string StallDetails(StallSample before, StallSample after, long freeBytes, long totalBytes, long privateBytes, long workingSetBytes, string place) =>
        $"За это время: пауза сборщика мусора {Math.Max(0, after.GcPauseMs - before.GcPauseMs):0} мс (сборок gen0 +{after.Gen0 - before.Gen0}, gen1 +{after.Gen1 - before.Gen1}, gen2 +{after.Gen2 - before.Gen2}); "
        + $"процессор: касса {Math.Max(0, after.ProcessCpuMs - before.ProcessCpuMs):0} мс, из них поток интерфейса {Math.Max(0, after.UiCpuMs - before.UiCpuMs):0} мс; "
        + $"ошибок страниц (подкачка) +{unchecked(after.PageFaults - before.PageFaults)}; свободно ОЗУ {freeBytes / (1024 * 1024)} из {totalBytes / (1024 * 1024)} МБ; "
        + $"касса: частная {privateBytes / (1024 * 1024)} МБ, в ОЗУ {workingSetBytes / (1024 * 1024)} МБ. Последнее поле в фокусе: {place}.";

    /// <summary>Замер счётчиков. Время «потока интерфейса» — того потока, что вызвал.</summary>
    public static StallSample Capture()
    {
        double processCpu = 0, threadCpu = 0;
        uint faults = 0;
        if (OperatingSystem.IsWindows())
        {
            if (GetProcessTimes(GetCurrentProcess(), out _, out _, out var kernel, out var user))
                processCpu = (kernel + user) / 10_000.0;
            if (GetThreadTimes(GetCurrentThread(), out _, out _, out kernel, out user))
                threadCpu = (kernel + user) / 10_000.0;
            faults = ReadMemory().PageFaultCount;
        }
        return new StallSample(GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration().TotalMilliseconds, processCpu, threadCpu, faults);
    }

    private static string Details(StallSample before, StallSample after)
    {
        long free = 0, total = 0, privateBytes = 0, workingSet = 0;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
                if (GlobalMemoryStatusEx(ref status))
                {
                    free = (long)status.AvailPhys;
                    total = (long)status.TotalPhys;
                }
                var memory = ReadMemory();
                privateBytes = (long)(ulong)memory.PagefileUsage;
                workingSet = (long)(ulong)memory.WorkingSetSize;
            }
        }
        catch (Exception)
        {
            // цифры памяти недоступны — остальное пишем
        }
        return StallDetails(before, after, free, total, privateBytes, workingSet, _lastPlace);
    }

    /// <summary>Что делает поток по данным Windows и сколько процессорного времени он набрал (мс).</summary>
    public static (string State, double CpuMs) DescribeThread(int threadId)
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            foreach (ProcessThread thread in process.Threads)
            {
                if (thread.Id != threadId || !OperatingSystem.IsWindows())
                    continue;
                var state = thread.ThreadState != System.Diagnostics.ThreadState.Wait
                    ? thread.ThreadState.ToString()
                    : "ждёт — " + thread.WaitReason switch
                    {
                        ThreadWaitReason.PageIn or ThreadWaitReason.PageOut or ThreadWaitReason.FreePage or ThreadWaitReason.VirtualMemory => $"подкачку памяти ({thread.WaitReason})",
                        ThreadWaitReason.LpcReceive or ThreadWaitReason.LpcReply => $"ответ другого процесса ({thread.WaitReason})",
                        ThreadWaitReason.UserRequest => "событие или замок (UserRequest)",
                        ThreadWaitReason.Suspended => "остановлен сборщиком или системой (Suspended)",
                        var other => other.ToString(),
                    };
                return (state, thread.TotalProcessorTime.TotalMilliseconds);
            }
        }
        catch (Exception ex)
        {
            return ("не прочитано: " + ex.Message, 0);
        }
        return ("не прочитано", 0);
    }

    /// <summary>Фоновый поток, раз в 2 с: интерфейс молчит дольше 5 с — строка сразу.</summary>
    private static void Watch()
    {
        try
        {
            var now = Environment.TickCount64;
            var ownGap = now - Interlocked.Exchange(ref _watchTick, now);
            var beat = _beat;
            if (beat is null || !ShouldReportOngoing(now - beat.Tick, ReferenceEquals(beat, _reportedBeat)))
                return;
            _reportedBeat = beat;
            var (state, uiCpu) = DescribeThread(_uiThreadId);
            var current = Capture();
            current = current with { UiCpuMs = uiCpu > 0 ? uiCpu : beat.Sample.UiCpuMs };
            PosLogger.Log($"Интерфейс не отвечает уже {(now - beat.Tick) / 1000} с. Поток интерфейса: {state}. {Details(beat.Sample, current)}"
                + (ownGap > OngoingReportAfterMs ? $" Фоновый сторож тоже не работал {ownGap / 1000} с (спал ПК или стояла вся программа)." : ""), "UI");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сторож подвисаний: {ex.Message}", "DEBUG");
        }
    }

    private static void NoteFocus(InputElement control, GotFocusEventArgs e)
    {
        if (!ReferenceEquals(e.Source, control))
            return;
        // только имена из разметки — набранное и названия товаров в журнал не попадают
        _lastPlace = $"{TopLevel.GetTopLevel(control)?.GetType().Name}/{control.GetType().Name} «{control.Name}» в {DateTime.Now:HH:mm:ss}";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public uint Size;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
    }

    private static MemoryCounters ReadMemory()
    {
        var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
        return K32GetProcessMemoryInfo(GetCurrentProcess(), ref counters, counters.Size) ? counters : default;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool GetThreadTimes(IntPtr thread, out long created, out long exited, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool K32GetProcessMemoryInfo(IntPtr process, ref MemoryCounters counters, uint size);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
