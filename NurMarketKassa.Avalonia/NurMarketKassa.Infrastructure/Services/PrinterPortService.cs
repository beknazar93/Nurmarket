using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

#nullable enable

namespace NurMarketKassa.Services;

/// <summary>Прямая отправка сырых байтов на LPT/COM или в очередь Windows.</summary>
public static class PrinterPortService
{
    public sealed record PortProbeResult(bool IsAvailable, string Message, string PortKind);

    /// <summary>2026-10-04, Android-касса: свой способ отправки байтов, который подставляет
    /// Android-программа при запуске (USB host «USB…», Bluetooth «BT:…», сеть «TCP:адрес:9100»).
    /// В Windows-кассе не задаётся (null) — путь печати прежний, без изменений.</summary>
    public static IPlatformPrinterTransport? PlatformTransport { get; set; }

    public static PortProbeResult ProbePort(string? rawPort)
    {
        var port = NormalizePort(rawPort);
        if (string.IsNullOrWhiteSpace(port))
            return new PortProbeResult(false, Tr.T("Порт не указан", "Порт көрсөтүлгөн эмес", "No port specified", "Port belirtilmedi", "Port ko'rsatilmagan"), "none");

        if (PlatformTransport is { } platform && platform.Handles(port))
            return platform.Probe(port);

        // 2026-11-01: сетевой принтер (TCP 9100) — только проба подключения, данные не отправляются. Идёт печать на этот адрес — не подключаемся
        // (многие принтеры принимают одно соединение): «занят».
        if (NetworkPrinterAddress.IsNetworkPort(port))
            return ProbeNetworkIdle(port, throttle: false)
                   ?? new PortProbeResult(true, Tr.T("● Занят — идёт печать", "● Бош эмес — басып жатат", "● Busy — printing", "● Meşgul — yazdırıyor", "● Band — chop etmoqda"), "tcp");

        if (WinUsbPrinterPort.IsWinUsbDevicePath(port))
        {
            return WinUsbPrinterPort.TryParseDevicePath(port, out var vid, out var pid, out var instTag) && WinUsbPrinterPort.Probe(vid, pid, instTag)
                ? new PortProbeResult(true, Tr.T("● Доступен (WinUSB)", "● Жеткиликтүү (WinUSB)", "● Available (WinUSB)", "● Kullanılabilir (WinUSB)", "● Mavjud (WinUSB)"), "winusb")
                : new PortProbeResult(false, Tr.T("○ Устройство WinUSB не найдено", "○ WinUSB түзмөгү табылган жок", "○ WinUSB device not found", "○ WinUSB cihazı bulunamadı", "○ WinUSB qurilmasi topilmadi"), "winusb");
        }

        if (HardwarePortHelper.LooksLikeComPort(port))
        {
            // 2026-10-04, Android: GetPortNames бросает исключение (нет доступа к /sys/class/tty) — безопасный список.
            var names = ScaleReaderService.GetAvailablePorts();
            var found = names.Any(p => string.Equals(p, port, StringComparison.OrdinalIgnoreCase));
            return found
                ? new PortProbeResult(true, Tr.T("● Доступен (COM)", "● Жеткиликтүү (COM)", "● Available (COM)", "● Kullanılabilir (COM)", "● Mavjud (COM)"), "com")
                : new PortProbeResult(false, Tr.T("○ COM не найден в системе", "○ COM системада табылган жок", "○ No COM port found in the system", "○ Sistemde COM bulunamadı", "○ Tizimda COM topilmadi"), "com");
        }

        // 2026-11-05 (аудит №3, А3-04): дальше — только Windows (QueryDosDevice, очередь печати winspool). На Android/Linux набор адреса в поле
        // «Порт принтера» («B», «BT», «USB:…» до полного адреса) падал DllNotFoundException на каждой букве и показывал окно «Ошибка».
        if (!OperatingSystem.IsWindows())
            return new PortProbeResult(false, Tr.T("○ Порт не распознан (примеры: BT:адрес, USB, TCP:192.168.1.50)", "○ Порт таанылган жок (мисал: BT:дарек, USB, TCP:192.168.1.50)", "○ Port not recognised (examples: BT:address, USB, TCP:192.168.1.50)", "○ Port tanınmadı (örnek: BT:adres, USB, TCP:192.168.1.50)", "○ Port tanilmadi (misol: BT:manzil, USB, TCP:192.168.1.50)"), "unknown");

        // 2026-11-13 (мастер «Подключить принтер»): USB напрямую через интерфейс usbprint «\\?\USB#VID_…» — подключено ли устройство (SetupAPI, без открытия).
        if (port.StartsWith(@"\\?\", StringComparison.Ordinal))
            return PrinterSetup.WindowsPrinterNative.ListUsbPrinters().Any(d => string.Equals(d.InterfacePath, port, StringComparison.OrdinalIgnoreCase))
                ? new PortProbeResult(true, Tr.T("● Доступен (USB напрямую)", "● Жеткиликтүү (USB түз)", "● Available (USB direct)", "● Kullanılabilir (USB doğrudan)", "● Mavjud (USB to'g'ridan-to'g'ri)"), "usbdirect")
                : new PortProbeResult(false, Tr.T("○ USB-принтер не подключён", "○ USB-принтер туташкан эмес", "○ USB printer is not connected", "○ USB yazıcı bağlı değil", "○ USB-printer ulanmagan"), "usbdirect");

        if (HardwarePortHelper.LooksLikeLptPort(port))
        {
            // Проверяем существование устройства через QueryDosDevice — без открытия
            // дескриптора, поэтому порт не блокируется для последующей печати.
            return LptDeviceExists(port)
                ? new PortProbeResult(true, Tr.T("● Доступен (LPT)", "● Жеткиликтүү (LPT)", "● Available (LPT)", "● Kullanılabilir (LPT)", "● Mavjud (LPT)"), "lpt")
                : new PortProbeResult(false, Tr.T("○ LPT не найден в системе (нет физического порта)", "○ LPT системада табылган жок (физикалык порт жок)", "○ No LPT port found (no physical port)", "○ Sistemde LPT bulunamadı (fiziksel port yok)", "○ Tizimda LPT topilmadi (fizik port yo'q)"), "lpt");
        }

        if (RawPrinterHelper.TryOpen(port, out var handle, out var win32Error))
        {
            handle.Dispose();
            return new PortProbeResult(true, Tr.T("● Доступен (очередь Windows)", "● Жеткиликтүү (Windows кезеги)", "● Available (Windows print queue)", "● Kullanılabilir (Windows yazdırma kuyruğu)", "● Mavjud (Windows navbati)"), "spooler");
        }

        return new PortProbeResult(false, Tr.T($"○ Недоступен (код Win32: {win32Error})", $"○ Жеткиликсиз (Win32 коду: {win32Error})", $"○ Unavailable (Win32 code: {win32Error})", $"○ Kullanılamıyor (Win32 kodu: {win32Error})", $"○ Mavjud emas (Win32 kodi: {win32Error})"), "unknown");
    }

    // 2026-09-16, живой баг из журнала кассы ("не отправляет печать ценника — код ошибки 5",
    // WinUsb Access Denied на устройстве, которое секундами раньше/позже успешно печатало):
    // PrinterKeepAliveService раз в 90с шлёт no-op на порт ЧЕКОВОГО принтера в фоне, а печать
    // ценника/этикетки идёт через этот же метод — если оба используют один физический USB-порт
    // (обычная ситуация с одним термопринтером на чеки и наклейки), их вызовы могли пересечься
    // по времени: WinUSB-устройства обычно не поддерживают два одновременных открытых хендла
    // (WinUsb_Initialize), несмотря на разрешающие флаги FILE_SHARE_* на уровне CreateFile.
    // Блокировка по порту гарантирует, что keep-alive и любая печать на ОДИН И ТОТ ЖЕ порт
    // никогда не выполняются параллельно из этого процесса.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> PortLocks =
        new(StringComparer.OrdinalIgnoreCase);

    private static object GetPortLock(string port) => PortLocks.GetOrAdd(port, static _ => new object());

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long At, PortProbeResult Result)> NetProbeCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>2026-11-01 (ревью): проба сетевого принтера под ЗАМКОМ порта, без ожидания. Идёт печать на этот адрес — null («занят»), к принтеру не
    /// подключаемся: многие LAN-принтеры принимают одно соединение, проба сорвала бы печать. <paramref name="throttle"/> — фоновый статус: не чаще
    /// раза в 10 с на адрес (в остальное время отдаётся прежний результат).</summary>
    public static PortProbeResult? ProbeNetworkIdle(string? rawPort, bool throttle)
    {
        var port = NormalizePort(rawPort);
        if (string.IsNullOrWhiteSpace(port))
            return NetworkPrinterAddress.Probe(rawPort);
        if (throttle && NetProbeCache.TryGetValue(port, out var cached) && Environment.TickCount64 - cached.At < 10_000)
            return cached.Result;
        var portLock = GetPortLock(port);
        if (!Monitor.TryEnter(portLock))
            return null;
        try
        {
            var result = NetworkPrinterAddress.Probe(port);
            NetProbeCache[port] = (Environment.TickCount64, result);
            return result;
        }
        finally
        {
            Monitor.Exit(portLock);
        }
    }



    // 2026-09-26, живой баг «касса иногда перестаёт печатать чеки до перезапуска»: запись в порт
    // не была ограничена по времени (WinUSB — без тайм-аута канала, copy /b — ReadToEnd до выхода
    // процесса, прямой порт — синхронная запись), а блокировка порта выше ждала бесконечно. Принтер,
    // переставший забирать данные (кончилась бумага, открыта крышка, уснул, завис), навсегда
    // оставлял первую печать висеть внутри блокировки — и все следующие чеки, keep-alive и
    // денежный ящик выстраивались за ней до перезапуска кассы. Воспроизведено стендом (канал,
    // который принимает соединение, но не читает): 1-я печать висит, 2-я ждёт порт вечно.
    // Теперь и ожидание порта, и сама запись ограничены по времени.
    private static readonly TimeSpan PortWaitLimit = TimeSpan.FromSeconds(15);

    /// <summary>Не чек, а служебная команда принтеру (ESC @, импульс ящика ESC p — 2–5 байт).</summary>
    private const int ServiceCommandMaxBytes = 16;

    /// <summary>Сколько даётся одной отправке: 8 с плюс время на большой (графический) чек из
    /// расчёта 40 КБ/с — медленнее реальной печати любого термопринтера.</summary>
    /// 2026-12-10 (жалоба клиентов: «чек на 100 и более товаров выходит не весь»): лимит считался только по байтам. Текстовый чек
    /// маленький по байтам (150 позиций ≈ 15 КБ → 8,4 с), а по ленте длинный (≈ 1 м — 10–25 с печати): принтер забирает данные
    /// со скоростью печати, и WinUSB (тайм-аут канала), copy /b на LPT (снятие процесса), COM и Android обрывали передачу посреди
    /// чека — хвост пропадал. Теперь лимит — по большему из байтов и длины ленты (строки и полосы картинки, 100 мс на строку),
    /// предел поднят с 60 с до 5 мин (чек на сотни позиций).
    internal static TimeSpan WriteTimeout(int payloadLength, int feedLines = 0) =>
        TimeSpan.FromMilliseconds(Math.Min(MaxWriteTimeoutMs, 8_000 + Math.Max(payloadLength / 40, feedLines * 100L)));

    /// <summary>2026-12-10: лимит отправки по самим байтам ESC/POS — с учётом длины ленты (<see cref="EstimateFeedLines"/>).</summary>
    internal static TimeSpan WriteTimeout(byte[] payload) =>
        WriteTimeout(payload.Length, EstimateFeedLines(payload));

    private const long MaxWriteTimeoutMs = 300_000;

    /// <summary>2026-12-10: COM — общий лимит, но не меньше времени передачи на 9600 бод (≈ 1,1 мс на байт).</summary>
    internal static TimeSpan ComWriteTimeout(byte[] payload) =>
        TimeSpan.FromMilliseconds(Math.Min(int.MaxValue, Math.Max(WriteTimeout(payload).TotalMilliseconds, 8_000 + payload.Length * 11L / 10)));

    /// <summary>2026-12-10: сколько строк ленты прокрутит принтер — LF и ESC d n; данные картинок (ESC *, GS v 0) и QR (GS ( …)
    /// пропускаются, чтобы байт 0x0A внутри картинки не считался строкой; GS v 0 считается полосами по 24 точки.</summary>
    internal static int EstimateFeedLines(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var lines = 0L;
        var i = 0;
        while (i < payload.Length)
        {
            var b = payload[i];
            if (b == 0x0A)
            {
                lines++;
                i++;
            }
            else if (b == 0x1B && i + 1 < payload.Length && payload[i + 1] == 0x2A && i + 4 < payload.Length)
            {
                var m = payload[i + 2];
                var n = payload[i + 3] + payload[i + 4] * 256;
                i += 5 + (m is 32 or 33 ? 3 : 1) * n; // LF после полосы посчитается сам
            }
            else if (b == 0x1B && i + 2 < payload.Length && payload[i + 1] == 0x64)
            {
                lines += payload[i + 2];
                i += 3;
            }
            else if (b == 0x1D && i + 7 < payload.Length && payload[i + 1] == 0x76 && payload[i + 2] == 0x30)
            {
                var x = payload[i + 4] + payload[i + 5] * 256;
                var y = payload[i + 6] + payload[i + 7] * 256;
                lines += (y + 23) / 24;
                i += 8 + x * y;
            }
            else if (b == 0x1D && i + 4 < payload.Length && payload[i + 1] == 0x28)
            {
                i += 5 + payload[i + 3] + payload[i + 4] * 256;
            }
            else
            {
                i++;
            }
        }
        return (int)Math.Min(lines, int.MaxValue);
    }

    public static void SendRawBytes(string? rawPort, byte[] payload, int retries = 3)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length == 0)
            throw new InvalidOperationException("Пустой буфер печати.");

        var port = NormalizePort(rawPort);
        if (string.IsNullOrWhiteSpace(port))
            throw new InvalidOperationException("Не указан порт принтера.");

        var attemptCount = Math.Clamp(retries, 1, 8);
        Exception? last = null;

        // 2026-10-16, проверка кода: это и есть общая очередь порта для ВСЕХ записей на принтер — чеки продаж, возврата
        // и обмена (OperationReceiptPrinter), повторная печать из «Продаж», импульс ящика, keep-alive, этикетки, табло:
        // все идут сюда, ключ — нормализованный порт (NormalizePort: без \\.\ и «:», заглавными). ReceiptPrintService.PrinterGate
        // поверх неё только задаёт порядок (фоновые чеки продаж по очереди, ящик после них). Не дождались порта за 15 с —
        // ошибка, а не запись «мимо очереди»: параллельная запись перемешала бы байты чеков на LPT/COM/WinUSB/Android, а
        // в очереди Windows второй чек ждал бы за первым и мог сниматься как «застрявший» (WaitForJob). Блокировка держится только в
        // синхронном коде этого метода (без await), а способы записи (WritePayload, Android-транспорт) сюда не возвращаются —
        // повторного входа с другого потока нет; зависшая запись отпускает порт по WriteTimeout.
        var portLock = GetPortLock(port);
        if (!Monitor.TryEnter(portLock, PortWaitLimit))
        {
            PosLogger.Log($"Порт {port}: занят предыдущей отправкой дольше {PortWaitLimit.TotalSeconds:0} с.", "PRINTER");
            throw new PrinterStalledException(
                $"Принтер на {port} занят: предыдущая печать не завершилась за {PortWaitLimit.TotalSeconds:0} с.");
        }

        try
        {
            for (var i = 0; i < attemptCount; i++)
            {
                try
                {
                    WritePayloadWithTimeout(port, payload, isKeepAlive: false);
                    PosLogger.Log($"Порт {port}: отправлено {payload.Length} байт", "PRINTER");
                    return;
                }
                catch (Exception ex) when (ex is PrinterStalledException or TimeoutException)
                {
                    // Принтер не забирает данные: повтор только удвоит ожидание кассира, а если принтер
                    // «оживёт» посреди повтора — чек выйдет дважды.
                    last = ex;
                    PosLogger.Log($"Порт {port}: попытка {i + 1}/{attemptCount} — {Describe(ex)}; повтор не делаю.", "PRINTER");
                    break;
                }
                catch (Exception ex)
                {
                    last = ex;
                    PosLogger.Log($"Порт {port}: попытка {i + 1}/{attemptCount} — {Describe(ex)}", "PRINTER");
                    Thread.Sleep(80 + 70 * i);
                }
            }
        }
        finally
        {
            Monitor.Exit(portLock);
        }

        if (last is PrinterStalledException or TimeoutException)
            throw new PrinterStalledException(last.Message, last);
        throw new InvalidOperationException($"Не удалось отправить данные на {port}: {last?.Message}", last);
    }

    /// <summary>Для фоновых отправок (keep-alive): только если порт сейчас свободен. Не ждёт чужую
    /// печать и не встаёт за ней в очередь — следующий тик всё равно придёт. В очередь Windows не
    /// добавляет задание, если в ней уже что-то лежит: выключенный принтер иначе копил бы по
    /// заданию каждые полторы минуты, и чек стоял бы за ними.</summary>
    public static bool TrySendKeepAlive(string? rawPort, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var port = NormalizePort(rawPort);
        if (string.IsNullOrWhiteSpace(port) || payload.Length == 0)
            return false;

        // 2026-11-05 (аудит №3, А3-03): на Android фоновая проверка Bluetooth/USB сама вызывала окна разрешений Android (Bluetooth через ~90 с
        // после входа, USB — с блокировкой порта на 30 с, чек в это время «не принимался») и подключалась к принтеру раз в 90 с впустую.
        // Разрешения просим только по действию кассира (печать, «Проверить»); сеть (TCP) проверяется как раньше.
        if (OperatingSystem.IsAndroid() && !NetworkPrinterAddress.IsNetworkPort(port))
            return false;

        var portLock = GetPortLock(port);
        if (!Monitor.TryEnter(portLock))
            return false;

        try
        {
            // 2026-11-01: сеть (TCP) — keep-alive только проверяет подключение: постоянного соединения нет, в принтер ничего не уходит.
            if (NetworkPrinterAddress.IsNetworkPort(port))
                return NetworkPrinterAddress.Probe(port, 1500).IsAvailable;

            if (IsSpoolerPort(port) && RawPrinterHelper.HasQueuedJobs(port))
                return false;

            WritePayloadWithTimeout(port, payload, isKeepAlive: true);
            return true;
        }
        finally
        {
            Monitor.Exit(portLock);
        }
    }

    /// <summary>Имя принтера Windows (очередь печати), а не LPT/COM/WinUSB/сетевой путь —
    /// та же развилка, что в <see cref="WritePayload"/>.</summary>
    public static bool IsSpoolerPort(string port) =>
        PlatformTransport?.Handles(port) != true
        && !WinUsbPrinterPort.IsWinUsbDevicePath(port)
        && !HardwarePortHelper.LooksLikeComPort(port)
        && !HardwarePortHelper.LooksLikeLptPort(port)
        && !NetworkPrinterAddress.IsNetworkPort(port)
        && !port.StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>Запись с жёстким лимитом времени. Сами способы записи тоже ограничены (WinUSB —
    /// тайм-аут канала, copy /b — снятие процесса, COM — WriteTimeout), это страховка на случай,
    /// если драйвер всё же не вернёт управление: запись идёт в отдельном потоке, при тайм-ауте он
    /// доживает сам, а порт освобождается для следующих чеков.</summary>
    private static void WritePayloadWithTimeout(string port, byte[] payload, bool isKeepAlive)
    {
        // 2026-12-10: COM пишет дольше (9600 бод) — общий лимит не меньше лимита самого порта (+1 с, чтобы сработал лимит порта).
        var timeout = PlatformTransport?.Handles(port) != true && HardwarePortHelper.LooksLikeComPort(port)
            ? ComWriteTimeout(payload) + TimeSpan.FromSeconds(1)
            : WriteTimeout(payload);
        var write = Task.Factory.StartNew(
            () => WritePayload(port, payload, isKeepAlive),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        bool finished;
        try
        {
            finished = write.Wait(timeout);
        }
        catch (AggregateException)
        {
            finished = true;
        }

        if (!finished)
        {
            _ = write.ContinueWith(
                t => PosLogger.Log(
                    $"Порт {port}: зависшая отправка завершилась позже {(t.IsFaulted ? "ошибкой — " + t.Exception?.GetBaseException().Message : "успешно")}.",
                    "PRINTER"),
                TaskScheduler.Default);
            throw new PrinterStalledException(
                $"Принтер на {port} не принял данные за {timeout.TotalSeconds:0} с — нет бумаги, открыта крышка, выключен или завис.");
        }

        write.GetAwaiter().GetResult();
    }

    // 2026-11-01: сетевые адреса «TCP:ip:9100», «NET:ip», «ip» приводятся к одному виду — один и тот же принтер = одна очередь/блокировка.
    public static string NormalizePort(string? raw)
    {
        var normalized = HardwarePortHelper.NormalizeLptPort(raw, "");
        return NetworkPrinterAddress.IsNetworkPort(normalized) ? NetworkPrinterAddress.Canonical(normalized) : normalized;
    }

    /// <summary>2026-12-05: все имена устройств Windows (QueryDosDevice без имени) — чтобы найти LPT с любым номером. Не Windows — пусто.</summary>
    public static IReadOnlyList<string> ListDosDeviceNames()
    {
        if (!OperatingSystem.IsWindows())
            return [];
        try
        {
            for (var size = 64 * 1024; size <= 1024 * 1024; size *= 4)
            {
                var buffer = new char[size];
                var len = QueryDosDevice(null, buffer, (uint)buffer.Length);
                if (len != 0)
                    return new string(buffer, 0, (int)len).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (Marshal.GetLastWin32Error() != 122)
                    break;
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Device names not listed: {ex.GetType().Name}", "WARNING");
        }
        return [];
    }

    /// <summary>Проверяет, существует ли LPT-устройство в системе (QueryDosDevice), не открывая порт.</summary>
    public static bool LptDeviceExists(string? rawPort)
    {
        var port = NormalizePort(rawPort);
        if (string.IsNullOrWhiteSpace(port))
            return false;

        // Имя для QueryDosDevice — без префикса \\.\ и без завершающего двоеточия.
        var deviceName = port.StartsWith(@"\\.\", StringComparison.Ordinal) ? port[4..] : port;
        deviceName = deviceName.TrimEnd(':');

        try
        {
            var buffer = new char[1024];
            var len = QueryDosDevice(deviceName, buffer, (uint)buffer.Length);
            if (len != 0)
                return true;

            // ERROR_INSUFFICIENT_BUFFER (122) тоже означает, что устройство существует.
            return Marshal.GetLastWin32Error() == 122;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Printer port probe failed: {ex.GetType().Name}", "DEBUG");
            return false;
        }
    }

    private static void WritePayload(string port, byte[] payload, bool isKeepAlive)
    {
        if (PlatformTransport is { } platform && platform.Handles(port))
        {
            platform.Write(port, payload, WriteTimeout(payload));
            return;
        }

        // 2026-11-01: сетевой принтер (LAN/Wi-Fi, TCP 9100) — чеки (ESC/POS) и этикетки (TSPL/ZPL/RAW) одинаково, соединение на одно задание.
        if (NetworkPrinterAddress.IsNetworkPort(port))
        {
            NetworkPrinterAddress.Write(port, payload, WriteTimeout(payload));
            return;
        }

        if (WinUsbPrinterPort.IsWinUsbDevicePath(port))
        {
            if (!WinUsbPrinterPort.TryParseDevicePath(port, out var vid, out var pid, out var instTag))
                throw new InvalidOperationException($"Не удалось разобрать адрес WinUSB-устройства «{port}».");

            // Тайм-аут канала чуть короче общего лимита записи, чтобы сработал именно он: WinUSB
            // тогда сам прерывает передачу и отпускает устройство.
            WinUsbPrinterPort.SendRawBytes(vid, pid, payload,
                (uint)Math.Max(3_000, WriteTimeout(payload).TotalMilliseconds - 2_000), instTag);
            return;
        }

        if (HardwarePortHelper.LooksLikeComPort(port))
        {
            WriteViaSerialPort(port, payload);
            return;
        }

        if (HardwarePortHelper.LooksLikeLptPort(port) || port.StartsWith(@"\\", StringComparison.Ordinal))
        {
            WriteViaDirectPort(port, payload);
            return;
        }

        // Короткие служебные команды (keep-alive, импульс денежного ящика) подтверждения печати не
        // ждут: при выключенном принтере ожидание ящика держало порт и задерживало чек на 4 с.
        if (isKeepAlive || payload.Length <= ServiceCommandMaxBytes)
        {
            var documentName = isKeepAlive ? RawPrinterHelper.KeepAliveDocumentName : "NurMarket drawer";
            if (!RawPrinterHelper.SendBytesToPrinter(port, payload, out var keepAliveError, documentName))
                throw new IOException($"Очередь Windows «{port}» не приняла данные (Win32: {keepAliveError}).");
            return;
        }

        var outcome = RawPrinterHelper.SendAndConfirm(port, payload, out var win32Error, out var stuckReason);
        if (outcome == RawPrinterHelper.JobOutcome.NotAccepted)
            throw new IOException($"Очередь Windows «{port}» не приняла данные (Win32: {win32Error}).");
        if (outcome == RawPrinterHelper.JobOutcome.Stuck)
            throw new PrinterStalledException(
                $"Принтер «{port}» не печатает: {stuckReason}. Задание снято из очереди Windows, чтобы чек не вышел позже сам.");
    }

    private static void WriteViaSerialPort(string port, byte[] payload)
    {
        using var serial = new SerialPort(port, 9600, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            // 2026-12-10 (чек на 100+ позиций выходил не весь): было 5 с на весь чек — на 9600 бод это ≈ 4,8 КБ, длинный чек обрывался.
            // Теперь — общий лимит по длине ленты, но не меньше времени передачи на 9600 бод (≈ 1,1 мс на байт).
            WriteTimeout = (int)ComWriteTimeout(payload).TotalMilliseconds,
            ReadTimeout = 500,
            DtrEnable = true,
            RtsEnable = true,
        };

        try
        {
            serial.Open();
            serial.Write(payload, 0, payload.Length);
            serial.BaseStream.Flush();
            Thread.Sleep(50);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new InvalidOperationException($"COM-порт {port} занят другим процессом.", ex);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"COM-порт {port}: {ex.Message}", ex);
        }
        finally
        {
            if (serial.IsOpen)
                serial.Close();
        }
    }

    private static void WriteViaDirectPort(string port, byte[] payload)
    {
        // На Windows LPT FileStream часто возвращает успех, но принтер молчит.
        // copy /b — проверенный способ доставки сырых ESC/POS на параллельный порт.
        if (HardwarePortHelper.LooksLikeLptPort(port))
        {
            WriteLpt(port, payload);
            return;
        }

        Exception? streamError = null;
        try
        {
            using var stream = OpenDeviceStream(port);
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
            Thread.Sleep(50);
            PosLogger.Log($"Прямая запись OK: {port}, bytes={payload.Length}", "PRINTER");
            return;
        }
        catch (Exception ex)
        {
            streamError = ex;
            PosLogger.Log($"Прямая запись не удалась ({port}): {Describe(ex)}", "PRINTER");
        }

        try
        {
            WriteViaCopyCommand(port, payload);
        }
        catch (Exception copyEx)
        {
            throw new InvalidOperationException(
                $"Не удалось отправить чек на {port}. Прямая запись: {streamError?.Message}; copy /b: {copyEx.Message}",
                copyEx);
        }
    }

    /// <summary>2026-12-05 (жалоба: встроенный принтер моноблока по LPT): сначала прежний copy /b, не прошёл — прямая запись в порт (cmd запрещён
    /// на части моноблоков, а проверка имени порта могла ошибиться). Принтер не забрал данные (PrinterStalledException) — второй раз не шлём.</summary>
    private static void WriteLpt(string port, byte[] payload)
    {
        Exception copyError;
        try
        {
            WriteViaCopyCommand(port, payload);
            return;
        }
        catch (InvalidOperationException ex)
        {
            copyError = ex;
        }

        try
        {
            using var stream = OpenDeviceStream(port);
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
            Thread.Sleep(50);
            PosLogger.Log($"{port}: copy /b не прошёл ({copyError.Message}); прямая запись в порт OK, bytes={payload.Length}", "PRINTER");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(LptFailedText(port, copyError.Message, (ex.InnerException ?? ex).Message), copyError);
        }
    }

    /// <summary>Понятная ошибка LPT: что проверить на месте и технические причины обоих способов.</summary>
    public static string LptFailedText(string port, string copyReason, string directReason) => Tr.T(
        $"Не удалось напечатать на {port}. Проверьте: принтер включён; в «Диспетчере устройств → Порты (COM и LPT)» есть {port}; параллельный порт включён в BIOS; если там принтер виден как COM или USB — выберите его. Причина: {copyReason} Прямая запись: {directReason}",
        $"{port} портуна басып чыгаруу мүмкүн болгон жок. Текшериңиз: принтер күйүк; «Диспетчер устройств → Порты (COM и LPT)» ичинде {port} бар; BIOS'то параллелдүү порт күйгүзүлгөн; принтер ал жерде COM же USB катары көрүнсө — ошону тандаңыз. Себеби: {copyReason} Түз жазуу: {directReason}",
        $"Could not print to {port}. Check: the printer is on; {port} is listed in Device Manager → Ports (COM & LPT); the parallel port is enabled in BIOS; if the printer shows there as COM or USB, choose that. Reason: {copyReason} Direct write: {directReason}",
        $"{port} bağlantı noktasına yazdırılamadı. Kontrol edin: yazıcı açık; Aygıt Yöneticisi → Bağlantı Noktaları (COM ve LPT) altında {port} var; BIOS'ta paralel port etkin; yazıcı orada COM veya USB olarak görünüyorsa onu seçin. Neden: {copyReason} Doğrudan yazma: {directReason}",
        $"{port} portiga chop etib bo'lmadi. Tekshiring: printer yoqilgan; «Qurilmalar dispetcheri → Portlar (COM va LPT)» ichida {port} bor; BIOS'da parallel port yoqilgan; printer u yerda COM yoki USB bo'lib ko'rinsa — o'shani tanlang. Sabab: {copyReason} To'g'ridan-to'g'ri yozish: {directReason}");

    private static Stream OpenDeviceStream(string port)
    {
        var candidates = BuildOpenCandidates(port);
        Exception? last = null;

        foreach (var candidate in candidates)
        {
            try
            {
                return new FileStream(
                    candidate,
                    FileMode.Open,
                    FileAccess.Write,
                    FileShare.ReadWrite,
                    4096,
                    FileOptions.WriteThrough);
            }
            catch (Exception ex)
            {
                last = ex;
            }

            try
            {
                var handle = CreateFile(
                    candidate,
                    NativeGenericWrite,
                    FileShare.ReadWrite,
                    IntPtr.Zero,
                    OpenExisting,
                    0,
                    IntPtr.Zero);

                if (handle.IsInvalid)
                {
                    var err = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    throw new IOException($"CreateFile({candidate}) код {err}.");
                }

                return new FileStream(handle, FileAccess.Write, bufferSize: 4096, isAsync: false);
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }

        throw new IOException($"Не удалось открыть порт «{port}».", last);
    }

    private static IEnumerable<string> BuildOpenCandidates(string port)
    {
        var normalized = port.Trim();
        if (normalized.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            yield return normalized;
            if (normalized.Length > 4)
                yield return normalized[4..];
            yield break;
        }

        if (HardwarePortHelper.LooksLikeLptPort(normalized))
        {
            yield return $@"\\.\{normalized}";
            yield return normalized;
            yield break;
        }

        yield return normalized;
        if (!normalized.StartsWith(@"\\", StringComparison.Ordinal))
            yield return $@"\\.\{normalized}";
    }

    private static void WriteViaCopyCommand(string port, byte[] payload)
    {
        // Если порт LPT и его физически нет в системе — не пытаемся слать вслепую.
        if (HardwarePortHelper.LooksLikeLptPort(port) && !LptDeviceExists(port))
        {
            throw new InvalidOperationException(
                $"Порт {port} не найден в системе. Проверьте кабель или наличие порта в Диспетчере устройств.");
        }

        // copy /b принимает короткое имя устройства (LPT1), а не путь \\.\LPT1.
        var target = port.StartsWith(@"\\.\", StringComparison.Ordinal) ? port[4..] : port;
        var tempFile = Path.Combine(Path.GetTempPath(), $"NurCrmKassa-print-{Guid.NewGuid():N}.bin");

        try
        {
            File.WriteAllBytes(tempFile, payload);
            // Лимит на copy /b: на выключенном/зависшем LPT-принтере copy ждёт бесконечно. Раньше
            // здесь стоял ReadToEnd ДО ожидания выхода — он ждал закрытия потока, то есть того же
            // бесконечного copy, и держал порт занятым до перезапуска кассы.
            var copyTimeout = (int)Math.Max(3_000, WriteTimeout(payload).TotalMilliseconds - 2_000);
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c copy /b \"{tempFile}\" \"{target}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });

            if (proc == null)
                throw new InvalidOperationException("Не удалось запустить copy /b.");

            var stdErrTask = proc.StandardError.ReadToEndAsync();
            _ = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(copyTimeout))
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch (Exception killEx)
                {
                    PosLogger.Log($"copy /b: не удалось снять зависший процесс: {killEx.Message}", "PRINTER");
                }

                throw new PrinterStalledException(
                    $"Принтер на {target} не принял чек за {copyTimeout / 1000} с — нет бумаги, открыта крышка, выключен или завис.");
            }

            proc.WaitForExit();
            var stdErr = stdErrTask.Wait(1_000) ? stdErrTask.Result : "";

            if (proc.ExitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(stdErr) ? "" : $" ({stdErr.Trim()})";
                throw new InvalidOperationException(
                    $"Порт {target} не найден в системе. Проверьте кабель или наличие порта в Диспетчере устройств.{detail}");
            }

            Thread.Sleep(80);
            PosLogger.Log($"copy /b OK: {target}, bytes={payload.Length}", "PRINTER");
        }
        catch (Exception ex) when (ex is InvalidOperationException or PrinterStalledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Не удалось отправить чек на {target} через copy /b: {ex.Message}",
                ex);
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile))
                    File.Delete(tempFile);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Printer temporary file cleanup failed: {ex.GetType().Name}", "WARNING");
            }
        }
    }

    private static string Describe(Exception ex) =>
        ex switch
        {
            Win32Exception w => $"{w.Message} (Win32 {w.NativeErrorCode})",
            UnauthorizedAccessException => "Отказано в доступе. Запустите кассу от имени администратора или закройте программу, занявшую порт.",
            _ => ex.Message,
        };

    /// <summary>Принтер не забирает данные или не печатает задание (нет бумаги, крышка, выключен,
    /// завис). Повторять отправку бессмысленно — это не сбой связи, а состояние принтера.</summary>
    public sealed class PrinterStalledException : IOException
    {
        public PrinterStalledException(string message, Exception? inner = null) : base(message, inner)
        {
        }
    }

    private const uint NativeGenericWrite = 0x40000000;
    private const uint OpenExisting = 3;

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        FileShare dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint QueryDosDevice(string? lpDeviceName, [Out] char[] lpTargetPath, uint ucchMax);
}
