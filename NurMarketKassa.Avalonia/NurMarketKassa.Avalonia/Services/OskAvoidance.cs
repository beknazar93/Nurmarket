using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes; // 2026-11-28: без полного имени — на Android это тип оболочки (Shell), как в AvaloniaWindowService
using Avalonia.Threading;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-11-28 (моноблок Tovi TQ8 1024×768, «неудобно»): экранная клавиатура Windows (osk.exe) — отдельное окно «поверх всех» в нижней трети экрана, окно кассы о ней
/// не знает. Диалог по центру (оплата, возврат, вход) и поле у его нижнего края оказывались ПОД клавиатурой — кассир печатал вслепую. Теперь после открытия клавиатуры
/// по касанию поля: (1) если поле перекрыто клавиатурой — окно-диалог сдвигается вверх ровно настолько, чтобы поле было видно (но не выше верха экрана); (2) то же поле
/// «подтягивается» прокруткой внутри окна (BringIntoView с запасом под клавиатуру) — для развёрнутого окна кассы; (3) когда клавиатуру закрыли — окно возвращается на место.
/// Расчёт сдвига — чистая функция <see cref="ComputeShift"/> (проверяется тестом). Сохранённые настройки и данные не затрагиваются.</summary>
public static class OskAvoidance
{
    /// <summary>Зазор между нижним краем поля и верхом клавиатуры, физических пикселей.</summary>
    public const int Margin = 12;

    /// <summary>На сколько пикселей сдвинуть окно по вертикали (отрицательное — вверх; 0 — не надо).
    /// <paramref name="fieldBottom"/> — нижний край поля на экране; <paramref name="oskTop"/> — верх клавиатуры; <paramref name="windowTop"/> — верх окна;
    /// <paramref name="workTop"/> — верх рабочей области экрана (выше окно не поднимаем, чтобы заголовок не ушёл за край).</summary>
    public static int ComputeShift(int fieldBottom, int oskTop, int windowTop, int workTop, int margin = Margin)
    {
        var overlap = fieldBottom + margin - oskTop;
        if (overlap <= 0)
            return 0;
        var room = Math.Max(0, windowTop - workTop);
        return -Math.Min(overlap, room);
    }

    private sealed class Saved
    {
        public PixelPoint Original;
    }

    private static readonly ConditionalWeakTable<Window, Saved> Shifted = new();
    private static DispatcherTimer? _watch;

    /// <summary>Вызывается после запуска/подъёма клавиатуры по касанию поля: через ~0,5 с (клавиатура ещё появляется) подвинуть окно/прокрутку.</summary>
    public static async void AfterKeyboardShown(TextBox box)
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            // 2026-12-03: клавиатура запускается в фоне — 0,55 с отсчитываем после запуска, как раньше.
            await WindowsOperatingSystemKeyboardService.Pending.ConfigureAwait(true);
            await Task.Delay(TimeSpan.FromMilliseconds(550)).ConfigureAwait(true);
            // 2026-12-03: поиск процесса osk и его окна — тоже не на потоке интерфейса.
            if (await FindOskAsync().ConfigureAwait(true) is { } osk)
                Adjust(box, osk);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"OSK: подвинуть поле не удалось: {ex.Message}", "WARNING");
        }
    }

    private static Task<PixelRect?> FindOskAsync() => Task.Run(() => TryGetOskRect(out var r) ? r : (PixelRect?)null);

    private static void Adjust(TextBox box, PixelRect osk)
    {
        if (TopLevel.GetTopLevel(box) is not Window window || !box.IsEffectivelyVisible)
            return;
        var scale = window.RenderScaling > 0 ? window.RenderScaling : 1.0;
        var fieldBottom = box.PointToScreen(new Point(0, box.Bounds.Height)).Y;
        var overlap = fieldBottom + Margin - osk.Y;
        if (overlap <= 0)
            return;

        // (2) прокрутка внутри окна: поле вместе с запасом «под клавиатуру» вносится в видимую область.
        box.BringIntoView(new Rect(0, 0, box.Bounds.Width, box.Bounds.Height + overlap / scale));

        // (1) окно-диалог (не развёрнутое) сдвигается вверх; после прокрутки пересчитываем, сколько ещё осталось.
        if (window.WindowState != WindowState.Normal)
            return;
        fieldBottom = box.PointToScreen(new Point(0, box.Bounds.Height)).Y;
        var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        var workTop = screen?.WorkingArea.Y ?? 0;
        var dy = ComputeShift(fieldBottom, osk.Y, window.Position.Y, workTop);
        if (dy == 0)
            return;
        if (!Shifted.TryGetValue(window, out _))
            Shifted.Add(window, new Saved { Original = window.Position });
        window.Position = new PixelPoint(window.Position.X, window.Position.Y + dy);
        PosLogger.Log($"OSK: окно {window.GetType().Name} поднято на {-dy} px, чтобы поле было над клавиатурой", "UI");
        StartWatch();
    }

    /// <summary>Пока есть сдвинутые окна — раз в секунду проверяем клавиатуру: закрыта — окна возвращаются на место.</summary>
    private static void StartWatch()
    {
        if (_watch is not null)
            return;
        _watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        var checking = false;
        _watch.Tick += async (_, _) =>
        {
            if (checking)
                return;
            checking = true;
            try
            {
                if (await FindOskAsync().ConfigureAwait(true) is not null)
                    return;
                _watch?.Stop();
                _watch = null;
                if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    foreach (var w in desktop.Windows.ToList())
                        if (Shifted.TryGetValue(w, out var saved))
                        {
                            Shifted.Remove(w);
                            if (w.IsVisible)
                                w.Position = saved.Original;
                        }
            }
            catch (Exception ex)
            {
                PosLogger.Log($"OSK: возврат окна на место: {ex.Message}", "WARNING");
            }
            finally
            {
                checking = false;
            }
        };
        _watch.Start();
    }

    private static bool TryGetOskRect(out PixelRect rect)
    {
        rect = default;
        var processes = Process.GetProcessesByName("osk");
        try
        {
            foreach (var p in processes)
            {
                var h = p.MainWindowHandle;
                if (h == IntPtr.Zero || !IsWindowVisible(h) || IsIconic(h) || !GetWindowRect(h, out var r))
                    continue;
                rect = new PixelRect(r.Left, r.Top, Math.Max(1, r.Right - r.Left), Math.Max(1, r.Bottom - r.Top));
                return true;
            }
        }
        finally
        {
            foreach (var p in processes)
                p.Dispose();
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);
}
