using System.IO.Ports;

namespace NurMarketKassa.Services;

/// <summary>Одна найденная точка подключения чекового принтера.</summary>
public sealed record DiscoveredPrinter(string Label, string DevicePath)
{
    /// <summary>2026-12-05 (жалоба: касса не видит встроенный принтер моноблока по LPT): пункт для выбора вручную — порт в системе не обнаружен.</summary>
    public bool NotDetected { get; init; }

    // ComboBox без явного ItemTemplate показывает ToString() каждого элемента.
    public override string ToString() => Label;

    /// <summary>2026-10-27 (приёмка Opus 26.10): «виртуальный» принтер (Microsoft Print to PDF, XPS, OneNote, факс, PDF-принтеры) —
    /// не принтер этикеток, его нельзя запоминать в настройках как принтер этикеток.</summary>
    public bool IsVirtual => PrinterDiscoveryService.IsVirtualDocumentPrinter(Label);
}

/// <summary>
/// Ищет доступные варианты подключения чекового принтера: установленные в Windows
/// принтеры (спулер — так обычно ставятся USB-модели, включая "Generic / Text Only"),
/// LPT-порты (с любым номером; LPT1–LPT3 можно выбрать и вручную) и COM-порты (старые последовательные модели).
/// </summary>
public static class PrinterDiscoveryService
{
    private static readonly string[] VirtualPrinterMarkers = ["pdf", "xps", "onenote", "fax", "document writer", "print to file", "snagit", "send to"];

    /// <summary>Имя похоже на виртуальный принтер документов (PDF/XPS/OneNote/факс). Реальные принтеры этикеток так не называются.</summary>
    public static bool IsVirtualDocumentPrinter(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        foreach (var marker in VirtualPrinterMarkers)
            if (name.Contains(marker, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static readonly string[] LptPortsToProbe = ["LPT1", "LPT2", "LPT3", "LPT4"];

    /// <summary>2026-12-05: эти порты всегда есть в списках выбора (с пометкой «не обнаружен») — на случай, если касса порт не увидела.</summary>
    private static readonly string[] ManualLptPorts = ["LPT1", "LPT2", "LPT3"];

    private static readonly System.Text.RegularExpressions.Regex LptName = new(@"(?<![A-Z0-9])LPT([1-9]\d{0,2})(?!\d)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static string? _lastLptLine;
    private static long _lastLptLineAt;
    private static volatile IReadOnlyList<string> _registryOnlyLpt = [];

    /// <summary>Итог поиска LPT: какие порты Windows открывает, какие записаны только в реестре, и строка для журнала.</summary>
    public sealed record LptScan(IReadOnlyList<string> Detected, IReadOnlyList<string> RegistryOnly, string Report);

    /// <summary>2026-12-05: порты LPT с любым номером — из обычного набора LPT1–LPT4, имён устройств Windows (QueryDosDevice) и реестра
    /// HKLM\HARDWARE\DEVICEMAP\PARALLEL PORTS. Порт, которого Windows не открывает, в «обнаруженные» не попадает — причина пишется в журнал.</summary>
    public static LptScan ScanLpt(IEnumerable<string> dosDeviceNames, IEnumerable<string> registryEntries, Func<string, bool> exists)
    {
        static IEnumerable<string> Names(IEnumerable<string> lines) =>
            lines.SelectMany(l => LptName.Matches(l ?? "").Select(m => "LPT" + m.Groups[1].Value));

        var dos = Names(dosDeviceNames).Distinct(StringComparer.Ordinal).OrderBy(x => int.Parse(x[3..])).ToList();
        var registry = registryEntries.ToList();
        var fromRegistry = Names(registry).Distinct(StringComparer.Ordinal).ToList();
        var detected = new List<string>();
        var dropped = new List<string>();
        foreach (var port in LptPortsToProbe.Concat(dos).Concat(fromRegistry).Distinct(StringComparer.Ordinal).OrderBy(x => int.Parse(x[3..])))
        {
            if (exists(port))
                detected.Add(port);
            else
                dropped.Add(port);
        }

        static string List(IReadOnlyCollection<string> items) => items.Count == 0 ? "нет" : string.Join(", ", items);
        var report = $"LPT scan: найдено — {List(detected)}; имена LPT в Windows — {List(dos)}; реестр PARALLEL PORTS — {List(registry)}; "
                     + $"отброшены (QueryDosDevice их не видит) — {List(dropped)}.";
        return new LptScan(detected, fromRegistry.Where(dropped.Contains).ToList(), report);
    }

    private static List<string> ReadParallelPortRegistry()
    {
        var result = new List<string>();
        if (!OperatingSystem.IsWindows())
            return result;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\PARALLEL PORTS");
            if (key is not null)
                foreach (var name in key.GetValueNames())
                    result.Add($"{name} = {key.GetValue(name)}");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"LPT registry read failed: {ex.GetType().Name}", "WARNING");
        }
        return result;
    }

    /// <summary>2026-12-05: пункты «выбрать вручную» — LPT1–LPT3, порты из реестра и уже записанные в настройках LPT, которых нет среди найденных.
    /// Настройки сами не меняются: это только строки списка.</summary>
    public static IReadOnlyList<DiscoveredPrinter> ManualLptEntries(IReadOnlyList<DiscoveredPrinter> found, IEnumerable<string?> alsoPorts)
    {
        var wanted = ManualLptPorts.Concat(alsoPorts.Where(HardwarePortHelper.LooksLikeLptPort).Select(x => HardwarePortHelper.NormalizeLptPort(x)));
        return wanted
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(port => !found.Any(f => string.Equals(HardwarePortHelper.NormalizeLptPort(f.DevicePath, ""), port, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => int.Parse(x[3..]))
            .Select(port => new DiscoveredPrinter(Tr.T($"🔌 {port} — выбрать вручную (не обнаружен)", $"🔌 {port} — кол менен тандоо (табылган жок)",
                $"🔌 {port} — choose manually (not detected)", $"🔌 {port} — elle seç (algılanmadı)", $"🔌 {port} — qo'lda tanlash (aniqlanmadi)"), port) { NotDetected = true })
            .ToList();
    }

    private static string? _lastWinUsbLine;
    private static long _lastWinUsbLineAt;

    /// <summary>Все варианты подключения: USB/очереди/LPT/COM и запомненные сетевые принтеры («🌐 Сеть: 192.168.1.50:9100»).
    /// 2026-11-01: сеть сама не сканируется — «Найти в сети» запускается только кнопкой.</summary>
    public static IReadOnlyList<DiscoveredPrinter> Discover()
    {
        var result = DiscoverLocal().ToList();
        try
        {
            var saved = new List<string>(NetworkPrinterAddress.Known());
            foreach (var current in new[] { UserPreferences.Instance.ReceiptDevicePath, UserPreferences.Instance.LabelPrinterDevicePath })
                if (NetworkPrinterAddress.IsNetworkPort(current))
                    saved.Add(NetworkPrinterAddress.Canonical(current));
            foreach (var net in saved.Distinct(StringComparer.OrdinalIgnoreCase))
                if (!result.Any(r => string.Equals(NetworkPrinterAddress.Canonical(r.DevicePath), net, StringComparison.OrdinalIgnoreCase)))
                    result.Add(NetworkPrinterAddress.ToDiscovered(net));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Network printer list failed: {ex.GetType().Name}", "WARNING");
        }
        // 2026-12-05: Windows — LPT можно выбрать вручную в любом списке, даже если порт не обнаружен (в конце списка, с пометкой).
        if (OperatingSystem.IsWindows())
        {
            var prefs = UserPreferences.Instance;
            result.AddRange(ManualLptEntries(result, _registryOnlyLpt.Concat(new[] { prefs.ReceiptDevicePath, prefs.LabelPrinterDevicePath, prefs.PoleDisplayComPort })));
        }
        return result;
    }

    private static IReadOnlyList<DiscoveredPrinter> DiscoverLocal()
    {
        var result = new List<DiscoveredPrinter>();

        // 2026-10-04, Android-касса: принтеры, которые видит сама платформа (USB host, Bluetooth).
        // В Windows-кассе PlatformTransport не задан — список прежний.
        try
        {
            if (PrinterPortService.PlatformTransport is { } platform)
                result.AddRange(platform.Discover());
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Printer enumeration (platform) failed: {ex.GetType().Name}", "WARNING");
        }

        // 2026-10-29: Android — ни очереди Windows, ни COM/LPT/WinUSB нет (журнал: DllNotFoundException winspool и
        // UnauthorizedAccessException GetPortNames при каждом открытии Настроек). Только то, что видит платформа (USB host, Bluetooth, сеть).
        if (OperatingSystem.IsAndroid())
            return result;

        // 2026-10-29: Linux/macOS — очередь Windows, WinUSB и LPT там нет (только устройства, CUPS и COM-переходники).
        if ((OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && !OperatingSystem.IsAndroid())
        {
            try
            {
                foreach (var com in SerialPort.GetPortNames().OrderBy(x => x, StringComparer.Ordinal))
                    result.Add(new DiscoveredPrinter($"🔌 {com} (serial)", com));
            }
            catch (Exception ex)
            {
                PosLogger.Log($"COM port enumeration failed: {ex.GetType().Name}", "WARNING");
            }
            return result;
        }

        try
        {
            foreach (var name in RawPrinterHelper.GetInstalledPrinterNames())
                result.Add(new DiscoveredPrinter($"🖨 {name}", name));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Printer enumeration (spooler) failed: {ex.GetType().Name}", "WARNING");
        }

        try
        {
            // Принтеры с драйвером WinUSB (установлен вручную через Zadig) — Windows вообще не
            // знает о них как о принтере/порте, видно только напрямую по VID/PID через libusb.
            var winUsbDevices = WinUsbPrinterPort.EnumerateDevices();
            foreach (var device in winUsbDevices)
                result.Add(new DiscoveredPrinter($"🔌 WinUSB {device.Label}", device.DevicePath));

            // Диагностика для случаев "касса не видит подключённый через Zadig принтер" —
            // 0 найденных устройств чаще всего означает, что в Zadig выбран не тот драйвер
            // (libusb-win32/libusbK вместо WinUSB — у них другой device interface GUID, см.
            // WinUsbPrinterPort.WinUsbInterfaceGuid) или устройство ещё не переподключено
            // после установки драйвера.
            var winUsbLine = winUsbDevices.Count == 0
                ? "WinUSB scan: устройств не найдено (проверьте, что в Zadig выбран драйвер именно WinUSB, и переподключите принтер после установки драйвера)."
                : $"WinUSB scan: найдено {winUsbDevices.Count} устройств(о) — {string.Join(", ", winUsbDevices.Select(d => d.Label))}.";
            // 2026-10-21 (пакет 6, п. 65): «Настройки кассы» ищут порты дважды при открытии (принтер и дисплей цены) — та же
            // строка в журнал не чаще раза в минуту (новый результат пишется сразу).
            if (!string.Equals(winUsbLine, _lastWinUsbLine, StringComparison.Ordinal)
                || Environment.TickCount64 - _lastWinUsbLineAt > 60_000)
            {
                _lastWinUsbLine = winUsbLine;
                _lastWinUsbLineAt = Environment.TickCount64;
                PosLogger.Log(winUsbLine, "INFO");
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"WinUSB printer enumeration failed: {ex.GetType().Name}", "WARNING");
        }

        try
        {
            // Дешёвые термопринтеры без спулерного драйвера видны только как "сырой" USB-порт
            // (Диспетчер устройств → "Порты USB для печати"). DevicePath в формате \\.\USBxxx
            // подхватывается WriteViaDirectPort в PrinterPortService — отдельного пути записи не нужно.
            foreach (var port in UsbRawPrinterPort.EnumeratePortNames())
                result.Add(new DiscoveredPrinter(Tr.T($"🔌 USB {port} (без драйвера)", $"🔌 USB {port} (драйверсиз)", $"🔌 USB {port} (no driver)", $"🔌 USB {port} (sürücüsüz)", $"🔌 USB {port} (drayversiz)"), $@"\\.\{port}"));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"USB raw printer port enumeration failed: {ex.GetType().Name}", "WARNING");
        }

        try
        {
            var scan = ScanLpt(PrinterPortService.ListDosDeviceNames(), ReadParallelPortRegistry(), PrinterPortService.LptDeviceExists);
            _registryOnlyLpt = scan.RegistryOnly;
            foreach (var lpt in scan.Detected)
                result.Add(new DiscoveredPrinter(Tr.T($"🔌 {lpt} (параллельный порт)", $"🔌 {lpt} (параллелдүү порт)", $"🔌 {lpt} (parallel port)", $"🔌 {lpt} (paralel port)", $"🔌 {lpt} (parallel port)"), lpt));
            // 2026-12-05: диагностика «касса не видит LPT» — та же строка в журнал не чаще раза в минуту.
            if (!string.Equals(scan.Report, _lastLptLine, StringComparison.Ordinal) || Environment.TickCount64 - _lastLptLineAt > 60_000)
            {
                _lastLptLine = scan.Report;
                _lastLptLineAt = Environment.TickCount64;
                PosLogger.Log(scan.Report, "INFO");
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"LPT scan failed: {ex.GetType().Name}", "WARNING");
        }

        try
        {
            foreach (var com in SerialPort.GetPortNames().OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                result.Add(new DiscoveredPrinter(Tr.T($"🔌 {com} (последовательный порт)", $"🔌 {com} (ырааттуу порт)", $"🔌 {com} (serial port)", $"🔌 {com} (seri port)", $"🔌 {com} (ketma-ket port)"), com));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"COM port enumeration failed: {ex.GetType().Name}", "WARNING");
        }

        return result;
    }
}
