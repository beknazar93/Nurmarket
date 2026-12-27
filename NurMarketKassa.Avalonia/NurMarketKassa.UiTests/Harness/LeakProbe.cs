using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace NurMarketKassa.UiTests.Harness;

/// <summary>2026-12-27 (утечка UI-прогона: после правки шрифтов testhost всё равно рос ~100 МБ/мин; снимок кучи — 24 окна, 64 Compositor, 24 SKSurface живы):
/// диагностика «какие окна переживают свой тест и кто их держит». Включается ТОЛЬКО переменной NURMARKET_LEAKPROBE=путь к файлу отчёта — в обычном прогоне ничего не делает.
/// Каждое открытое окно запоминается слабой ссылкой с номером открытия; на каждом 150-м открытии — полная сборка мусора, и окна, открытые больше 300 открытий назад
/// и всё ещё живые, пишутся в отчёт (тип, видимость) с цепочкой удержания <see cref="HeapPath.Find"/> для первых нескольких типов.</summary>
internal static class LeakProbe
{
    private static readonly string? ReportPath = Environment.GetEnvironmentVariable("NURMARKET_LEAKPROBE");
    private static readonly List<(WeakReference<Window> Ref, int Seq, string Type)> Tracked = new();
    private static readonly HashSet<string> Explained = new();
    private static int _seq;

    [ModuleInitializer]
    internal static void Hook()
    {
        if (string.IsNullOrEmpty(ReportPath))
            return;
        Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => OnOpened(w), RoutingStrategies.Direct | RoutingStrategies.Bubble);
        Write($"=== LeakProbe start {DateTime.Now:HH:mm:ss}");
    }

    private static void OnOpened(Window w)
    {
        _seq++;
        Tracked.Add((new WeakReference<Window>(w), _seq, w.GetType().Name));
        if (_seq % 150 == 0)
            Check();
    }

    private static void Check()
    {
        try
        {
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Tracked.RemoveAll(t => !t.Ref.TryGetTarget(out _));
            var stale = Tracked.Where(t => _seq - t.Seq > 300).ToList();
            var mem = GC.GetTotalMemory(false) / (1024 * 1024);
            var ws = Environment.WorkingSet / (1024 * 1024);
            Write($"--- seq {_seq}: живых окон {Tracked.Count}, старых (>300 открытий назад) {stale.Count}; куча {mem} МБ, WS {ws} МБ");
            foreach (var g in stale.GroupBy(t => t.Type).OrderByDescending(g => g.Count()))
                Write($"    {g.Key} ×{g.Count()} (открыты №{string.Join(",", g.Select(t => t.Seq).Take(5))})");
            foreach (var t in stale)
            {
                if (Explained.Count >= 6 || !Explained.Add(t.Type) || !t.Ref.TryGetTarget(out var w))
                    continue;
                Write($"    ЦЕПОЧКА {t.Type} (IsVisible={w.IsVisible}, PlatformImpl={(w.PlatformImpl is null ? "null" : "есть")}):");
                Write("      " + HeapPath.Find(w).Replace("\n", "\n      "));
            }
        }
        catch (Exception ex)
        {
            Write("LeakProbe ошибка: " + ex.Message);
        }
    }

    private static void Write(string line)
    {
        try { File.AppendAllText(ReportPath!, line + Environment.NewLine); } catch { /* отчёт не обязателен */ }
    }
}
