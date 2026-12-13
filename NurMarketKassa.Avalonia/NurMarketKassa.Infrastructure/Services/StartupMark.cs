using System.Diagnostics;

namespace NurMarketKassa.Services;

/// <summary>2026-11-05 (аудит скорости, 20.1): метка STARTUP в журнале — сколько прошло от запуска процесса до первого окна кассира.
/// Пишется один раз за запуск; нужна для сравнения «до/после» следующих шагов ускорения старта.</summary>
public static class StartupMark
{
    private static int _done;
    private static DateTime _procStart;
    private static double _lastStep;

    /// <summary>2026-12-10 (скорость запуска Android, цель окно кассира ≤ 8 с): промежуточные метки «[STARTUP] шаг …» — где именно уходит время до первого окна.
    /// Стоит один вызов Now и одна строка журнала на шаг; ошибки замера не мешают запуску.</summary>
    public static void Step(string label)
    {
        try
        {
            if (_procStart == default)
            {
                using var proc = Process.GetCurrentProcess();
                _procStart = proc.StartTime;
            }
            var t = (DateTime.Now - _procStart).TotalSeconds;
            var d = t - _lastStep;
            _lastStep = t;
            PosLogger.Log(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"шаг «{label}»: {t:0.00} с от запуска (+{d:0.00} с)"), "STARTUP");
        }
        catch
        {
            // метка — только для замеров
        }
    }

    public static void FirstWindowShown(string what)
    {
        if (Interlocked.Exchange(ref _done, 1) != 0)
            return;
        try
        {
            using var proc = Process.GetCurrentProcess();
            var seconds = (DateTime.Now - proc.StartTime).TotalSeconds;
            PosLogger.Log(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"до первого окна кассира ({what}): {seconds:0.0} с от запуска процесса"), "STARTUP");
        }
        catch
        {
            // метка — только для замеров
        }
    }
}
