using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-12 (владелец: «веб- и встроенная камера как сканер штрихкодов и QR-кодов (раздел для кассы)»): камера как сканер в Windows — тот же вход,
/// что у Android (<see cref="CameraScan.Scanner"/>): окно «Сканер камерой» (<see cref="CameraScannerWindow"/>) поверх активного окна, живое видео и разбор кадров —
/// WebView2 + ZXing (<see cref="WebView2CameraSource"/>, <see cref="CameraBarcodeDecoder"/>). Код возвращается так же, как у Android-сканера: в чек, в поиск, в карточку товара, на склад.
///
/// Кнопка камеры: показывать только при найденной камере (<see cref="HasCamera"/> — список устройств Windows через SetupAPI, камера не открывается и не занимается),
/// это решение вместо «показывать всегда»: кассиру без камеры лишняя кнопка в строке чека мешает; настройка «Камера как сканер» (Принтер и печать) позволяет
/// включить кнопку всегда (виртуальные камеры SetupAPI не видит) или убрать совсем. Файл только для Windows (в сборках Linux и Android не участвует).</summary>
internal static class WindowsCameraScanner
{
    private static bool _open;

    /// <summary>Поставить сканер камеры (вызывается при старте кассы и программы владельца).</summary>
    public static void Install()
    {
        if (!OperatingSystem.IsWindows())
            return;
        CameraScan.Scanner = ScanAsync;
        CameraScan.ManyScanner = ScanManyAsync;
        CameraScan.DevicePresentProbe = HasCamera;
        CameraScannerWindow.BeepAction = Beep;
        CameraScanUi.Instance.StartMonitoring();
        CameraScanUi.Instance.Refresh();
    }

    private static Task<string?> ScanAsync() => OpenAsync(null);

    /// <summary>2026-12-13: «подряд» — окно не закрывается после кода (массовая приёмка).</summary>
    private static Task ScanManyAsync(Action<string> onCode) => OpenAsync(onCode);

    private static async Task<string?> OpenAsync(Action<string>? onCode)
    {
        if (_open)
            return null;
        var owner = FindOwner();
        if (owner is null)
            return null;
        _open = true;
        try
        {
            var window = new CameraScannerWindow(new WebView2CameraSource(), onCode);
            await window.ShowDialog(owner).ConfigureAwait(true);
            return window.Result;
        }
        finally
        {
            _open = false;
        }
    }

    private static Window? FindOwner() =>
        Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.Windows.LastOrDefault(w => w.IsActive && w.IsVisible) ?? desktop.MainWindow
            : null;

    /// <summary>Короткий сигнал «считано» (1800 Гц, 90 мс) в фоне.</summary>
    private static void Beep() => Task.Run(() =>
    {
        try { Console.Beep(1800, 90); }
        catch { /* нет звуковой карты — не страшно */ }
    });

    // ----------------------------------------------------------------- есть ли камера (без открытия)

    private static readonly Guid VideoCameraClass = new("E5323777-F976-4F5B-9B55-B94699C46E44"); // KSCATEGORY_VIDEO_CAMERA (Windows 10+)
    private static readonly Guid VideoClass = new("6994AD05-93EF-11D0-A3CC-00A0C9223196");       // KSCATEGORY_VIDEO (старые драйверы)

    private const uint DigcfPresent = 0x2, DigcfDeviceInterface = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public int CbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SpDeviceInterfaceData data);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    /// <summary>Есть ли в системе включённое устройство видеозахвата (камера). Не открывает камеру. Ошибка проверки — «есть» (лучше показать кнопку).</summary>
    public static bool HasCamera()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            return AnyInterface(VideoCameraClass) || AnyInterface(VideoClass);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Камера-сканер: список камер Windows не прочитан ({ex.GetType().Name}).", "WARNING");
            return true;
        }
    }

    private static bool AnyInterface(Guid classGuid)
    {
        var set = SetupDiGetClassDevsW(ref classGuid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (set == IntPtr.Zero || set == new IntPtr(-1))
            return false;
        try
        {
            var data = new SpDeviceInterfaceData { CbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };
            return SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref classGuid, 0, ref data);
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
    }
}
