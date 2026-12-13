using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-11 (оптимизация под слабые моноблоки «3 в 1»): какая отрисовка РЕАЛЬНО поднялась и на какой видеокарте — в журнал при старте.
/// Раньше в журнале была только выбранная настройка («Авто»), а при «Авто» Avalonia молча уходит с ANGLE на программную отрисовку (старый драйвер Intel HD,
/// удалённый рабочий стол) — по журналу клиента нельзя было понять, что окно рисуется ЦП. Плюс предупреждение «мало места на диске» (SSD 64 ГБ / eMMC).</summary>
public static class RenderInfo
{
    /// <summary>Порог свободного места системного диска данных, ниже которого предупреждаем.</summary>
    public const long LowDiskBytes = 3L * 1024 * 1024 * 1024;

    /// <summary>Чистое правило: мало ли места (0 — неизвестно, не предупреждаем).</summary>
    public static bool IsDiskLow(long freeBytes) => freeBytes > 0 && freeBytes < LowDiskBytes;

    /// <summary>true — отрисовка идёт на ЦП (нет графического контекста Avalonia), false — на видеокарте, null — не удалось определить.</summary>
    public static bool? IsSoftwareRendering()
    {
        try
        {
            // Current == null — Program не готовил режим отрисовки (стенды, тесты Headless): ничего не утверждаем, поведение прежнее.
            // 2026-12-12 (Sunmi T2 Mini «всё в 5–7 раз медленнее»): на Android тоже — Avalonia при сбое EGL молча уходит на программную отрисовку,
            // а по журналу клиента этого не видно. На Android RenderModeSettings не готовится, поэтому условие Current там не проверяем.
            if (!OperatingSystem.IsAndroid() && (!OperatingSystem.IsWindows() || RenderModeSettings.Current is null))
                return null;
            // AvaloniaLocator.Current в Avalonia 11 internal — через отражение (как в тестовой оснастке TestApp).
            var current = typeof(AvaloniaLocator).GetProperty("Current", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)?.GetValue(null);
            var getService = current?.GetType().GetMethod("GetService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, null, [typeof(Type)], null);
            return getService is null ? null : getService.Invoke(current, [typeof(IPlatformGraphics)]) is null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Свободное место на диске с данными кассы, байт (0 — не определено).</summary>
    public static long FreeBytesOnDataDrive()
    {
        try
        {
            // 2026-12-13 (Sunmi T2 Mini: «0.8 ГБ», а на /data 5,6 ГБ): на Android/Linux корень пути — «/» (системный раздел), а данные лежат на другом разделе.
            // Там DriveInfo берёт statvfs по самой папке данных — место того раздела, где она лежит.
            var full = Path.GetFullPath(AppPaths.Local);
            if (!OperatingSystem.IsWindows())
                return Directory.Exists(full) ? new DriveInfo(full).AvailableFreeSpace : 0;
            var root = Path.GetPathRoot(full);
            return string.IsNullOrEmpty(root) ? 0 : new DriveInfo(root).AvailableFreeSpace;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>Строка журнала: выбранный и реальный режим отрисовки, видеокарта, свободное место (чистая функция — тесты).</summary>
    public static string Line(string chosenMode, bool? software, string gpu, long freeBytes) =>
        $"Отрисовка: настройка «{chosenMode}», реально {(software is null ? "не определено" : software.Value ? "ПРОГРАММНАЯ (на процессоре)" : OperatingSystem.IsAndroid() ? "видеокарта (OpenGL ES)" : "видеокарта (ANGLE/OpenGL)")}, "
        + $"видеокарта «{(string.IsNullOrWhiteSpace(gpu) ? "—" : gpu)}», свободно на диске данных {(freeBytes <= 0 ? "—" : (freeBytes / (1024.0 * 1024 * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ГБ")}.";

    public static string LowDiskMessage(long freeBytes)
    {
        var gb = (freeBytes / (1024.0 * 1024 * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        return Tr.T(
            $"На диске осталось мало места: {gb} ГБ. База кассы, обновления и чеки могут перестать записываться. Освободите место: корзина, папка «Загрузки», старые программы.",
            $"Дискте орун аз калды: {gb} ГБ. Кассанын базасы, жаңыртуулар жана чектер жазылбай калышы мүмкүн. Орун бошотуңуз: себет, «Жүктөлгөндөр» папкасы, эски программалар.",
            $"Disk space is low: {gb} GB left. The till database, updates and receipts may stop being saved. Free up space: recycle bin, Downloads folder, old programs.",
            $"Diskte az yer kaldı: {gb} GB. Kasa veritabanı, güncellemeler ve fişler kaydedilemeyebilir. Yer açın: geri dönüşüm kutusu, İndirilenler klasörü, eski programlar.",
            $"Diskda joy kam qoldi: {gb} GB. Kassa bazasi, yangilanishlar va cheklar yozilmay qolishi mumkin. Joy bo'shating: savat, «Yuklanganlar» papkasi, eski dasturlar.");
    }

    /// <summary>2026-12-13 (аудит 13.12, А-9): имя видеокарты на Android (GL_RENDERER) — ставит Android-часть (нужен EGL аппарата); зовётся из фонового потока.</summary>
    public static Func<string>? AndroidGpuNameProvider { get; set; }

    /// <summary>Имя видеокарты (Windows, EnumDisplayDevices: адаптер, к которому подключён основной экран; Android — GL_RENDERER). Пусто — не определено.</summary>
    public static string GpuName()
    {
        try
        {
            if (OperatingSystem.IsAndroid())
                return AndroidGpuNameProvider?.Invoke() ?? "";
            if (!OperatingSystem.IsWindows())
                return "";
            var names = new List<string>();
            for (uint i = 0; i < 8; i++)
            {
                var d = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (!EnumDisplayDevices(null, i, ref d, 0))
                    break;
                var name = d.DeviceString?.Trim();
                if (!string.IsNullOrEmpty(name) && !names.Contains(name))
                    names.Add(name);
            }
            return string.Join("; ", names);
        }
        catch
        {
            return "";
        }
    }

    /// <summary>Главное окно показано: в журнал — реальная отрисовка, видеокарта и место на диске; при нехватке места — предупреждение (не чаще раза в сутки).
    /// Всё определение идёт в фоне, поток интерфейса не занят.</summary>
    public static void LogAtStartup(IUserPrompts? prompts)
    {
        _ = Task.Run(() =>
        {
            try
            {
                var chosen = RenderModeSettings.Current is { } d ? RenderModeSettings.Title(d.Effective) : "—";
                var free = FreeBytesOnDataDrive();
                PosLogger.Log(Line(chosen, IsSoftwareRendering(), GpuName(), free), "INFO");
                if (!IsDiskLow(free))
                    return;
                PosLogger.Log($"Мало места на диске данных: {free / (1024 * 1024)} МБ свободно (порог {LowDiskBytes / (1024 * 1024)} МБ).", "WARNING");
                var marker = Path.Combine(AppPaths.Local, AppMode.DataFolderName, "disk-low-warned");
                if (File.Exists(marker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(marker) < TimeSpan.FromHours(24))
                    return;
                Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
                File.WriteAllText(marker, DateTime.UtcNow.ToString("s"));
                Avalonia.Threading.Dispatcher.UIThread.Post(() => prompts?.ShowWarning(LowDiskMessage(free)), Avalonia.Threading.DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Отрисовка/диск: сведения не получены ({ex.Message}).", "WARNING");
            }
        });
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);
}
