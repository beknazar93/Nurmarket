using System.Globalization;
using System.Net.Sockets;
using Android;
using Android.App;
using Android.Bluetooth;
using Android.Content;
using Android.Content.PM;
using Android.Hardware.Usb;
using Android.OS;
using NurMarketKassa.Services;

namespace NurMarketKassa.Droid;

/// <summary>2026-10-04, Android-касса: печать чека (ESC/POS) без драйверов Windows.
///
/// В поле «Порт принтера» настроек кассы пишется:
///   USB                 — первый USB-принтер (встроенный принтер кассового аппарата обычно виден так);
///   USB:0FE6:811E       — USB-принтер с этими VID:PID (шестнадцатеричные, как в «Диспетчере устройств»);
///   BT:00:11:22:33:44:55 — Bluetooth-принтер (сначала сопрягите его в настройках Android);
///   BT                  — первый сопряжённый Bluetooth-принтер;
///   TCP:192.168.1.50    — сетевой принтер (порт 9100 по умолчанию), TCP:адрес:порт — с другим портом.
/// Все команды (чек, денежный ящик, этикетки TSPL, табло) идут через PrinterPortService.SendRawBytes,
/// поэтому работают и они. Отправка уже идёт в фоновом потоке с ограничением времени.
/// НЕ ПРОВЕРЕНО на устройстве.</summary>
internal sealed class AndroidPrinterTransport : IPlatformPrinterTransport
{
    private const string ActionUsbPermission = "kg.nurmarket.kassa.USB_PERMISSION";
    private const int DefaultTcpPort = 9100;
    private const int UsbChunk = 16 * 1024;
    private static readonly Java.Util.UUID SppUuid = Java.Util.UUID.FromString("00001101-0000-1000-8000-00805F9B34FB")!;

    public bool Handles(string port) =>
        IsUsb(port) || IsBluetooth(port) || IsTcp(port);

    private static bool IsUsb(string port) => port == "USB" || port.StartsWith("USB:", StringComparison.Ordinal);
    private static bool IsBluetooth(string port) => port == "BT" || port.StartsWith("BT:", StringComparison.Ordinal);
    private static bool IsTcp(string port) =>
        port.StartsWith("TCP:", StringComparison.Ordinal) || port.StartsWith("NET:", StringComparison.Ordinal)
        || port.StartsWith("IP:", StringComparison.Ordinal);

    public void Write(string port, byte[] payload, TimeSpan timeout)
    {
        if (IsTcp(port))
            WriteTcp(port, payload, timeout);
        else if (IsBluetooth(port) && IsBuiltInPort(port) && AndroidSunmiPrinterService.IsCandidate)
            WriteBuiltInSunmi(port, payload, timeout);
        else if (IsBluetooth(port))
            WriteBluetooth(port, payload, timeout);
        else
            WriteUsb(port, payload, timeout);
    }

    public PrinterPortService.PortProbeResult Probe(string port)
    {
        try
        {
            if (IsTcp(port))
            {
                var (host, tcpPort) = ParseTcp(port);
                using var client = new TcpClient();
                var ok = client.ConnectAsync(host, tcpPort).Wait(TimeSpan.FromSeconds(2)) && client.Connected;
                return ok
                    ? new(true, Tr.T($"● Доступен (сеть {host}:{tcpPort})", $"● Жеткиликтүү (тармак {host}:{tcpPort})", $"● Available (network {host}:{tcpPort})", $"● Kullanılabilir (ağ {host}:{tcpPort})", $"● Mavjud (tarmoq {host}:{tcpPort})"), "tcp")
                    : new(false, Tr.T($"○ Нет ответа от {host}:{tcpPort}", $"○ {host}:{tcpPort} жооп бербейт", $"○ No answer from {host}:{tcpPort}", $"○ {host}:{tcpPort} yanıt vermiyor", $"○ {host}:{tcpPort} javob bermayapti"), "tcp");
            }

            if (IsBluetooth(port))
            {
                // 2026-12-11: встроенный принтер Sunmi при выключенном Bluetooth печатает через службу принтера — порт доступен.
                if (IsBuiltInPort(port) && AndroidSunmiPrinterService.IsCandidate
                    && Adapter is not { IsEnabled: true } && AndroidSunmiPrinterService.IsAvailable())
                    return new(true, Tr.T("● Встроенный принтер (служба Sunmi, без Bluetooth)", "● Камтылган принтер (Sunmi кызматы, Bluetooth'сүз)", "● Built-in printer (Sunmi service, no Bluetooth)", "● Dahili yazıcı (Sunmi hizmeti, Bluetooth'suz)", "● Ichki printer (Sunmi xizmati, Bluetooth'siz)"), "sunmi");
                _probeOnly = true; // 2026-12-10: проверка порта в настройках окно Bluetooth не открывает
                BluetoothDevice? device;
                try { device = FindBluetoothDevice(port); }
                finally { _probeOnly = false; }
                return device is not null
                    ? new(true, Tr.T($"● Найден (Bluetooth {device.Name})", $"● Табылды (Bluetooth {device.Name})", $"● Found (Bluetooth {device.Name})", $"● Bulundu (Bluetooth {device.Name})", $"● Topildi (Bluetooth {device.Name})"), "bt")
                    : new(false, Tr.T("○ Bluetooth-принтер не сопряжён", "○ Bluetooth-принтер жупташтырылган эмес", "○ Bluetooth printer is not paired", "○ Bluetooth yazıcı eşleştirilmemiş", "○ Bluetooth-printer ulanmagan"), "bt");
            }

            var usb = FindUsbDevice(port, out _);
            return usb is not null
                ? new(true, Tr.T($"● Найден (USB {usb.VendorId:X4}:{usb.ProductId:X4})", $"● Табылды (USB {usb.VendorId:X4}:{usb.ProductId:X4})", $"● Found (USB {usb.VendorId:X4}:{usb.ProductId:X4})", $"● Bulundu (USB {usb.VendorId:X4}:{usb.ProductId:X4})", $"● Topildi (USB {usb.VendorId:X4}:{usb.ProductId:X4})"), "usb")
                : new(false, Tr.T("○ USB-принтер не найден", "○ USB-принтер табылган жок", "○ USB printer not found", "○ USB yazıcı bulunamadı", "○ USB-printer topilmadi"), "usb");
        }
        catch (Exception ex)
        {
            return new(false, "○ " + ex.Message, "android");
        }
    }

    // ---------------- Сеть (TCP 9100, «RAW»/JetDirect) ----------------

    // 2026-11-01: разбор адреса — общий для Windows/Linux/Android (NetworkPrinterAddress в Infrastructure).
    private static (string Host, int Port) ParseTcp(string port) => NetworkPrinterAddress.ParseOrThrow(port);

    // 2026-11-02 (финальная приёмка 1.17.73): запись по сети — общая с Windows (NetworkPrinterAddress.Write): подключение можно повторить, а обрыв
    // после начала записи — PrinterStalledException, SendRawBytes его не повторяет (иначе частичный чек и дубли).
    private static void WriteTcp(string port, byte[] payload, TimeSpan timeout) => NetworkPrinterAddress.Write(port, payload, timeout);

    // ---------------- Bluetooth (SPP) ----------------

    private static BluetoothAdapter? Adapter =>
        (AndroidBootstrap.AppContext.GetSystemService(Context.BluetoothService) as BluetoothManager)?.Adapter;

    private static void EnsureBluetoothPermission()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(31))
            return;
        if (AndroidBootstrap.AppContext.CheckSelfPermission(Manifest.Permission.BluetoothConnect) == Permission.Granted)
            return;
        // 2026-11-05 (аудит №4, А4-12/А4-13): раньше право запрашивалось и сразу бросалась ошибка — первый чек после установки
        // не печатался. Теперь ждём ответ в окне Android (до 45 с) и печатаем дальше; код 4712 — в таблице AndroidPermissions.
        AndroidPermissions.RequestAndWait(AndroidPermissions.Bluetooth, TimeSpan.FromSeconds(45),
            Manifest.Permission.BluetoothConnect, Manifest.Permission.BluetoothScan);
        if (AndroidBootstrap.AppContext.CheckSelfPermission(Manifest.Permission.BluetoothConnect) == Permission.Granted)
            return;
        throw new InvalidOperationException(Tr.T("Разрешите программе доступ к Bluetooth (окно Android) и повторите печать.", "Программага Bluetooth'ка уруксат бериңиз (Android терезеси) жана басып чыгарууну кайталаңыз.", "Allow Bluetooth access for the app (Android prompt) and print again.", "Uygulamaya Bluetooth erişimi verin (Android penceresi) ve yeniden yazdırın.", "Dasturga Bluetooth ruxsatini bering (Android oynasi) va qayta chop eting."));
    }

    /// <summary>2026-12-10: порт — встроенный принтер терминала (адрес Sunmi, либо «BT» на аппарате Sunmi/iMin).</summary>
    private static bool IsBuiltInPort(string port)
    {
        if (port.StartsWith("BT:", StringComparison.Ordinal))
            return string.Equals(port[3..].Trim(), AndroidBuiltInPrinter.SunmiInnerPrinterAddress, StringComparison.OrdinalIgnoreCase);
        var maker = Build.Manufacturer ?? "";
        return port == "BT" && (maker.Contains("sunmi", StringComparison.OrdinalIgnoreCase) || maker.Contains("imin", StringComparison.OrdinalIgnoreCase));
    }

    [ThreadStatic] private static bool _probeOnly;
    private static bool ProbeOnly => _probeOnly;

    /// <summary>2026-12-10: показать системное окно «Включить Bluetooth?» (кнопки «Разрешить» / «Отклонить»); нет окна — настройки Bluetooth.
    /// Запуск окна — с главного потока приложения не требуется: печать идёт в фоновом потоке, Activity.StartActivity потокобезопасен.</summary>
    private static void AskToEnableBluetooth()
    {
        try
        {
            var ctx = AndroidBootstrap.CurrentActivity ?? (Context)AndroidBootstrap.AppContext;
            var intent = new Intent(BluetoothAdapter.ActionRequestEnable);
            if (ctx is not Activity)
                intent.AddFlags(ActivityFlags.NewTask);
            try { ctx.StartActivity(intent); }
            catch (ActivityNotFoundException)
            {
                var settings = new Intent(Android.Provider.Settings.ActionBluetoothSettings);
                if (ctx is not Activity)
                    settings.AddFlags(ActivityFlags.NewTask);
                ctx.StartActivity(settings);
            }
            PosLogger.Log("Android: Bluetooth выключен — кассиру показано окно «Включить Bluetooth» (встроенный принтер).", "PRINTER");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Android: окно включения Bluetooth не открылось — {ex.Message}", "WARNING");
        }
    }

    private static BluetoothDevice? FindBluetoothDevice(string port)
    {
        EnsureBluetoothPermission();
        var adapter = Adapter ?? throw new InvalidOperationException(Tr.T("На аппарате нет Bluetooth.", "Аппаратта Bluetooth жок.", "This device has no Bluetooth.", "Cihazda Bluetooth yok.", "Qurilmada Bluetooth yo'q."));
        if (!adapter.IsEnabled)
        {
            // 2026-12-10 (аудит Android, п. 3.2): встроенный принтер Sunmi/iMin работает только через виртуальный Bluetooth — выключенный Bluetooth
            // кассиру нужно объяснить прямо и дать включить одним нажатием (системное окно «Включить Bluetooth?»; без него — настройки Bluetooth).
            if (IsBuiltInPort(port))
            {
                if (!ProbeOnly)
                    AskToEnableBluetooth();
                throw new InvalidOperationException(Tr.T("Включите Bluetooth — встроенный принтер Sunmi работает через него. Нажмите «Разрешить» в окне Android.",
                    "Bluetooth'ту күйгүзүңүз — Sunmi'нин камтылган принтери ал аркылуу иштейт. Android терезесинде «Уруксат берүү» баскычын басыңыз.",
                    "Turn on Bluetooth — the built-in Sunmi printer works through it. Tap \"Allow\" in the Android prompt.",
                    "Bluetooth'u açın — Sunmi'nin yerleşik yazıcısı onun üzerinden çalışır. Android penceresinde \"İzin ver\"e dokunun.",
                    "Bluetooth'ni yoqing — Sunmi'ning o'rnatilgan printeri u orqali ishlaydi. Android oynasida \"Ruxsat berish\"ni bosing."));
            }
            throw new InvalidOperationException(Tr.T("Bluetooth выключен — включите его в настройках Android.", "Bluetooth өчүк — Android жөндөөлөрүнөн күйгүзүңүз.", "Bluetooth is off — turn it on in Android settings.", "Bluetooth kapalı — Android ayarlarından açın.", "Bluetooth o'chiq — Android sozlamalarida yoqing."));
        }

        if (port.StartsWith("BT:", StringComparison.Ordinal) && port.Length > 3)
        {
            var mac = port[3..].Trim();
            return BluetoothAdapter.CheckBluetoothAddress(mac) ? adapter.GetRemoteDevice(mac) : null;
        }

        // «BT» — первый сопряжённый принтер: класс «изображение/печать» или имя с printer/pos.
        // 2026-10-05: встроенный принтер POS-терминала («InnerPrinter» Sunmi/iMin, «BluetoothPrinter») — первым.
        var bonded = adapter.BondedDevices?.ToList() ?? new List<BluetoothDevice>();
        return bonded.FirstOrDefault(AndroidBuiltInPrinter.IsBuiltIn)
               ?? bonded.FirstOrDefault(d => d.BluetoothClass?.MajorDeviceClass == MajorDeviceClass.Imaging)
               ?? bonded.FirstOrDefault(d => (d.Name ?? "").Contains("print", StringComparison.OrdinalIgnoreCase)
                                             || (d.Name ?? "").Contains("pos", StringComparison.OrdinalIgnoreCase)
                                             || (d.Name ?? "").Contains("inner", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>2026-12-11 (аудит Android 11.12, п. 3.1): встроенный принтер Sunmi — сначала виртуальный Bluetooth «InnerPrinter» (без окон
    /// и запросов), а если он недоступен (Bluetooth выключен, нет права, не сопряжён, не подключился — ничего ещё не отправлено) —
    /// служба принтера Sunmi (sendRAWData). Нет и службы — прежний путь Bluetooth с его окнами и понятной ошибкой.</summary>
    private static void WriteBuiltInSunmi(string port, byte[] payload, TimeSpan timeout)
    {
        var limit = timeout > TimeSpan.Zero ? timeout : TimeSpan.FromSeconds(15);
        string? reason = null;
        BluetoothSocket? socket = null;
        try
        {
            var permitted = !OperatingSystem.IsAndroidVersionAtLeast(31)
                            || AndroidBootstrap.AppContext.CheckSelfPermission(Manifest.Permission.BluetoothConnect) == Permission.Granted;
            if (!permitted)
                reason = "нет права Bluetooth";
            else if (Adapter is not { IsEnabled: true })
                reason = "Bluetooth выключен";
            else
            {
                BluetoothDevice? device;
                _probeOnly = true;
                try { device = FindBluetoothDevice(port); }
                finally { _probeOnly = false; }
                if (device is null)
                    reason = "InnerPrinter не сопряжён";
                else
                {
                    try { Adapter?.CancelDiscovery(); } catch { /* поиск не шёл */ }
                    socket = ConnectBluetooth(device, TimeSpan.FromSeconds(Math.Min(8, limit.TotalSeconds)));
                }
            }
        }
        catch (Exception ex)
        {
            reason = ex.Message; // до записи: ничего не напечатано
            socket = null;
        }

        if (socket is not null)
        {
            WriteToBluetoothSocket(socket, payload, limit);
            return;
        }

        PosLogger.Log($"Принтер Sunmi: виртуальный Bluetooth недоступен ({reason}) — печать через службу принтера.", "PRINTER");
        if (AndroidSunmiPrinterService.TryWrite(payload, timeout))
            return;
        // службы нет — прежний путь: окно «Включить Bluetooth», права, понятная ошибка
        WriteBluetooth(port, payload, timeout);
    }

    private static void WriteBluetooth(string port, byte[] payload, TimeSpan timeout)
    {
        // 2026-11-05 (аудит №3, А3-02): подключение и запись — с тайм-аутом; обрыв ПОСЛЕ начала записи — PrinterStalledException
        // (SendRawBytes его не повторяет: часть чека уже могла напечататься, повтор дал бы дубль), как для сети в 1.17.73.
        var limit = timeout > TimeSpan.Zero ? timeout : TimeSpan.FromSeconds(15);
        var device = FindBluetoothDevice(port)
                     ?? throw new IOException(Tr.T("Bluetooth-принтер не найден среди сопряжённых устройств.", "Bluetooth-принтер жупташтырылган түзмөктөрдүн арасында табылган жок.", "Bluetooth printer not found among paired devices.", "Bluetooth yazıcı eşleştirilmiş cihazlar arasında bulunamadı.", "Bluetooth-printer ulangan qurilmalar orasida topilmadi."));
        try { Adapter?.CancelDiscovery(); } catch { /* поиск не шёл */ }
        // 2026-11-05 (аудит №4, А4-11): дешёвые 58-мм принтеры не принимают «защищённый» сокет («read failed, socket might closed»).
        // Пробуем по очереди: обычный → «небезопасный» → скрытый createRfcommSocket(1); удачный способ запоминаем по адресу.
        // Каждая попытка — не дольше 8 с (раньше три повтора по 15 с держали порт до 45 с). Все попытки неудачны — ничего не печаталось;
        // повтор самим кассиром (PrinterStalledException — SendRawBytes не повторяет, чтобы не копить очередь ожиданий).
        var socket = ConnectBluetooth(device, TimeSpan.FromSeconds(Math.Min(8, limit.TotalSeconds)));
        WriteToBluetoothSocket(socket, payload, limit);
    }

    // 2026-12-11: запись в подключённый сокет вынесена — общая для обычного Bluetooth и встроенного принтера Sunmi.
    private static void WriteToBluetoothSocket(BluetoothSocket socket, byte[] payload, TimeSpan limit)
    {
        using var socketGuard = socket;
        var stream = socket.OutputStream ?? throw new IOException("Bluetooth: нет потока записи");
        var write = Task.Run(() =>
        {
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
        });
        bool written;
        try { written = write.Wait(limit); }
        catch (AggregateException ae)
        {
            PosLogger.Log($"Bluetooth: запись прервалась ({ae.InnerException?.GetType().Name}); повтор не делаю.", "PRINTER");
            throw new PrinterPortService.PrinterStalledException(BluetoothInterruptedText(), ae.InnerException);
        }
        if (!written)
        {
            try { socket.Close(); } catch { /* закрытие сокета прерывает зависшую запись */ }
            PosLogger.Log("Bluetooth: запись не завершилась за отведённое время; повтор не делаю.", "PRINTER");
            throw new PrinterPortService.PrinterStalledException(BluetoothInterruptedText());
        }
        // Многие Bluetooth-принтеры теряют хвост чека, если соединение закрыть сразу.
        Thread.Sleep(Math.Min(1500, 200 + payload.Length / 20));
        socket.Close();
    }

    // 2026-11-06: В4 А5-15 — Dictionary без блокировки, а пишут его две одновременные печати (чек и этикетка): ConcurrentDictionary.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> BluetoothMethod = new(StringComparer.OrdinalIgnoreCase);

    private static BluetoothSocket? CreateBluetoothSocket(BluetoothDevice device, int method)
    {
        switch (method)
        {
            case 1:
                return device.CreateInsecureRfcommSocketToServiceRecord(SppUuid);
            case 2:
                // Скрытый метод createRfcommSocket(int) — последний запасной путь; на новых Android может быть закрыт.
                var m = device.Class?.GetMethod("createRfcommSocket", Java.Lang.Integer.Type);
                var created = m?.Invoke(device, new Java.Lang.Integer(1));
                return created is null ? null : Android.Runtime.Extensions.JavaCast<BluetoothSocket>(created);
            default:
                return device.CreateRfcommSocketToServiceRecord(SppUuid);
        }
    }

    private static BluetoothSocket ConnectBluetooth(BluetoothDevice device, TimeSpan perAttempt)
    {
        var key = device.Address ?? "";
        var first = BluetoothMethod.TryGetValue(key, out var known) ? known : 0;
        string? lastError = null;
        // 2026-11-06: В4 А5-15 — общий предел на все три способа 12 с (раньше 3 × 8 = 24 с при отказе принтера, порт всё это время занят).
        var deadline = DateTime.UtcNow.AddSeconds(12);
        for (var i = 0; i < 3; i++)
        {
            var left = deadline - DateTime.UtcNow;
            if (i > 0 && left < TimeSpan.FromSeconds(1))
                break;
            if (i > 0)
                Thread.Sleep(300); // между способами — пауза, чтобы стек Bluetooth освободил прошлый сокет
            if (left > TimeSpan.Zero && left < perAttempt)
                perAttempt = left;
            var method = (first + i) % 3;
            BluetoothSocket? socket = null;
            try
            {
                socket = CreateBluetoothSocket(device, method);
                if (socket is null)
                    continue;
                var s = socket;
                var connect = Task.Run(() => s.Connect());
                if (connect.Wait(perAttempt))
                {
                    BluetoothMethod[key] = method;
                    if (method != 0)
                        PosLogger.Log($"Bluetooth: подключение способом {method} (0 — обычный, 1 — небезопасный, 2 — запасной).", "PRINTER");
                    return socket;
                }
                lastError = "timeout";
            }
            catch (AggregateException ae)
            {
                lastError = ae.InnerException?.Message ?? ae.Message;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }
            try { socket?.Close(); } catch { /* закрываем, чтобы поток подключения не держал RFCOMM */ }
            socket?.Dispose();
        }
        PosLogger.Log($"Bluetooth: не удалось подключиться ни одним способом ({lastError}).", "PRINTER");
        throw new PrinterPortService.PrinterStalledException(Tr.T(
            "Не удалось подключиться к Bluetooth-принтеру. Проверьте, что он включён и рядом, и повторите печать.",
            "Bluetooth-принтерге туташуу мүмкүн болгон жок. Анын күйгүзүлгөнүн жана жакын экенин текшерип, кайра басыңыз.",
            "Could not connect to the Bluetooth printer. Check that it is on and nearby, then print again.",
            "Bluetooth yazıcıya bağlanılamadı. Açık ve yakında olduğundan emin olun, sonra yeniden yazdırın.",
            "Bluetooth-printerga ulanib bo'lmadi. U yoqilgani va yaqinda ekanini tekshiring, so'ng qayta chop eting."));
    }

    private static string BluetoothInterruptedText() => Tr.T(
        "Связь с Bluetooth-принтером оборвалась. Проверьте, не напечатался ли чек, и только потом печатайте заново.",
        "Bluetooth-принтер менен байланыш үзүлдү. Чек басылганын текшерип, андан кийин кайра басыңыз.",
        "The connection to the Bluetooth printer was lost. Check whether the receipt printed before printing again.",
        "Bluetooth yazıcı bağlantısı koptu. Fişin basılıp basılmadığını kontrol edin, sonra yeniden yazdırın.",
        "Bluetooth-printer bilan aloqa uzildi. Chek chop etilganini tekshiring, keyin qayta chop eting.");

    // ---------------- USB host ----------------

    private static UsbManager Usb =>
        AndroidBootstrap.AppContext.GetSystemService(Context.UsbService) as UsbManager
        ?? throw new InvalidOperationException("USB host недоступен на этом аппарате.");

    private static UsbDevice? FindUsbDevice(string port, out (UsbInterface Intf, UsbEndpoint Out)? endpoint)
    {
        endpoint = null;
        int? vid = null, pid = null;
        var parts = port.Split(':');
        if (parts.Length >= 3
            && int.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)
            && int.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var p))
        {
            vid = v;
            pid = p;
        }

        UsbDevice? fallback = null;
        (UsbInterface, UsbEndpoint)? fallbackEp = null;
        foreach (var device in Usb.DeviceList?.Values ?? Enumerable.Empty<UsbDevice>())
        {
            if (vid is not null && (device.VendorId != vid || device.ProductId != pid))
                continue;
            for (var i = 0; i < device.InterfaceCount; i++)
            {
                var intf = device.GetInterface(i);
                if (intf is null)
                    continue;
                var outEp = FindBulkOut(intf);
                if (outEp is null)
                    continue;
                // Класс 7 — принтер. Без VID:PID берём только его; с VID:PID — любой bulk OUT.
                if (intf.InterfaceClass == UsbClass.Printer)
                {
                    endpoint = (intf, outEp);
                    return device;
                }
                if (vid is not null && fallback is null)
                {
                    fallback = device;
                    fallbackEp = (intf, outEp);
                }
            }
        }

        endpoint = fallbackEp;
        return fallback;
    }

    private static UsbEndpoint? FindBulkOut(UsbInterface intf)
    {
        for (var e = 0; e < intf.EndpointCount; e++)
        {
            var ep = intf.GetEndpoint(e);
            if (ep is not null && ep.Type == UsbAddressing.XferBulk && ep.Direction == UsbAddressing.Out)
                return ep;
        }
        return null;
    }

    private static void WriteUsb(string port, byte[] payload, TimeSpan timeout)
    {
        var device = FindUsbDevice(port, out var endpoint);
        if (device is null || endpoint is null)
            throw new IOException(Tr.T("USB-принтер не найден. Проверьте кабель или укажите USB:VID:PID.", "USB-принтер табылган жок. Кабелди текшериңиз же USB:VID:PID көрсөтүңүз.", "USB printer not found. Check the cable or specify USB:VID:PID.", "USB yazıcı bulunamadı. Kabloyu kontrol edin veya USB:VID:PID belirtin.", "USB-printer topilmadi. Kabelni tekshiring yoki USB:VID:PID kiriting."));

        EnsureUsbPermission(device);

        var (intf, outEp) = endpoint.Value;
        var connection = Usb.OpenDevice(device)
                         ?? throw new IOException(Tr.T("Не удалось открыть USB-принтер.", "USB-принтерди ачуу мүмкүн болбоду.", "Could not open the USB printer.", "USB yazıcı açılamadı.", "USB-printerni ochib bo'lmadi."));
        try
        {
            if (!connection.ClaimInterface(intf, true))
                throw new IOException(Tr.T("USB-принтер занят другой программой.", "USB-принтерди башка программа колдонуп жатат.", "The USB printer is used by another app.", "USB yazıcı başka bir uygulama tarafından kullanılıyor.", "USB-printer boshqa dastur tomonidan band."));
            var deadline = DateTime.UtcNow + timeout;
            var offset = 0;
            while (offset < payload.Length)
            {
                var chunk = Math.Min(UsbChunk, payload.Length - offset);
                var left = (int)Math.Max(1000, (deadline - DateTime.UtcNow).TotalMilliseconds);
                var sent = connection.BulkTransfer(outEp, payload, offset, chunk, Math.Min(left, 10_000));
                if (sent <= 0)
                    throw new PrinterPortService.PrinterStalledException(Tr.T("USB-принтер не принимает данные — нет бумаги, открыта крышка или выключен.", "USB-принтер маалымат кабыл албай жатат — кагаз жок, капкагы ачык же өчүк.", "The USB printer does not accept data — out of paper, cover open or turned off.", "USB yazıcı veri kabul etmiyor — kağıt yok, kapak açık veya kapalı.", "USB-printer ma'lumot qabul qilmayapti — qog'oz yo'q, qopqoq ochiq yoki o'chiq."));
                offset += sent;
                if (DateTime.UtcNow > deadline)
                    throw new TimeoutException("USB: время отправки истекло.");
            }
        }
        finally
        {
            try { connection.ReleaseInterface(intf); } catch { /* устройство уже отключено */ }
            connection.Close();
        }
    }

    private static readonly object PermissionLock = new();
    private static ManualResetEventSlim? _permissionWait;

    private static void EnsureUsbPermission(UsbDevice device)
    {
        var usb = Usb;
        if (usb.HasPermission(device))
            return;

        lock (PermissionLock)
        {
            if (usb.HasPermission(device))
                return;
            var wait = new ManualResetEventSlim(false);
            _permissionWait = wait;
            var context = AndroidBootstrap.AppContext;
            var receiver = new PermissionReceiver();
            var filter = new IntentFilter(ActionUsbPermission);
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                context.RegisterReceiver(receiver, filter, ReceiverFlags.NotExported);
            else
                context.RegisterReceiver(receiver, filter);
            try
            {
                var intent = new Intent(ActionUsbPermission).SetPackage(context.PackageName);
                var flags = OperatingSystem.IsAndroidVersionAtLeast(31) ? PendingIntentFlags.Mutable : 0;
                var pending = PendingIntent.GetBroadcast(context, 0, intent, flags);
                usb.RequestPermission(device, pending);
                // Кассир отвечает на окно Android «Разрешить доступ к USB-устройству?».
                wait.Wait(TimeSpan.FromSeconds(30));
            }
            finally
            {
                try { context.UnregisterReceiver(receiver); } catch { /* уже снят */ }
                _permissionWait = null;
            }
        }

        if (!usb.HasPermission(device))
            throw new InvalidOperationException(Tr.T("Нет разрешения на USB-принтер. Нажмите «Разрешить» в окне Android и повторите печать.", "USB-принтерге уруксат жок. Android терезесинде «Уруксат берүү» басып, кайра басып чыгарыңыз.", "No permission for the USB printer. Tap “Allow” in the Android prompt and print again.", "USB yazıcı için izin yok. Android penceresinde “İzin ver”e dokunun ve yeniden yazdırın.", "USB-printerga ruxsat yo'q. Android oynasida «Ruxsat berish»ni bosing va qayta chop eting."));
    }

    /// <summary>Принтер подключили, пока касса открыта (Android прислал USB_DEVICE_ATTACHED):
    /// разрешение уже выдано — просто пишем в журнал.</summary>
    public static void OnDeviceAttached(Intent? intent)
    {
        if (intent?.Action != UsbManager.ActionUsbDeviceAttached)
            return;
        var device = intent.GetParcelableExtra(UsbManager.ExtraDevice) as UsbDevice;
        if (device is not null)
            PosLogger.Log($"Android: подключено USB-устройство {device.VendorId:X4}:{device.ProductId:X4} {device.ProductName}.", "PRINTER");
    }

    private sealed class PermissionReceiver : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.Action == ActionUsbPermission)
                _permissionWait?.Set();
        }
    }

    /// <summary>Принтеры для списка «найденные» в настройках кассы: USB-устройства с каналом записи
    /// и сопряжённые Bluetooth-устройства. Сетевой принтер вписывается вручную: TCP:адрес.</summary>
    public IReadOnlyList<DiscoveredPrinter> Discover()
    {
        var list = new List<DiscoveredPrinter>();
        try
        {
            foreach (var device in Usb.DeviceList?.Values ?? Enumerable.Empty<UsbDevice>())
            {
                var hasOut = false;
                var isPrinter = false;
                for (var i = 0; i < device.InterfaceCount; i++)
                {
                    if (device.GetInterface(i) is not { } intf || FindBulkOut(intf) is null)
                        continue;
                    hasOut = true;
                    isPrinter |= intf.InterfaceClass == UsbClass.Printer;
                }
                if (!hasOut)
                    continue;
                var name = $"{device.ManufacturerName} {device.ProductName}".Trim();
                var path = $"USB:{device.VendorId:X4}:{device.ProductId:X4}";
                list.Add(new DiscoveredPrinter(
                    Tr.T($"🔌 USB {name} ({path[4..]}){(isPrinter ? "" : " — не принтер?")}",
                        $"🔌 USB {name} ({path[4..]}){(isPrinter ? "" : " — принтер эмеспи?")}",
                        $"🔌 USB {name} ({path[4..]}){(isPrinter ? "" : " — not a printer?")}",
                        $"🔌 USB {name} ({path[4..]}){(isPrinter ? "" : " — yazıcı değil mi?")}",
                        $"🔌 USB {name} ({path[4..]}){(isPrinter ? "" : " — printer emasmi?")}"),
                    path));
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Android: список USB-принтеров — {ex.Message}", "PRINTER");
        }

        try
        {
            var granted = !OperatingSystem.IsAndroidVersionAtLeast(31)
                          || AndroidBootstrap.AppContext.CheckSelfPermission(Manifest.Permission.BluetoothConnect) == Permission.Granted;
            if (granted && Adapter is { IsEnabled: true } adapter)
            {
                foreach (var device in adapter.BondedDevices ?? Enumerable.Empty<BluetoothDevice>())
                {
                    if (string.IsNullOrWhiteSpace(device.Address))
                        continue;
                    // 2026-10-05: встроенный принтер POS-терминала — первым в списке и с понятной подписью.
                    if (AndroidBuiltInPrinter.IsBuiltIn(device))
                        list.Insert(0, new DiscoveredPrinter(
                            Tr.T($"🧾 Встроенный принтер кассы ({device.Name})", $"🧾 Кассанын ичиндеги принтер ({device.Name})",
                                $"🧾 Built-in till printer ({device.Name})", $"🧾 Kasanın dahili yazıcısı ({device.Name})",
                                $"🧾 Kassaning ichki printeri ({device.Name})"),
                            "BT:" + device.Address));
                    else
                        list.Add(new DiscoveredPrinter($"📶 Bluetooth {device.Name} ({device.Address})", "BT:" + device.Address));
                }
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Android: список Bluetooth-устройств — {ex.Message}", "PRINTER");
        }

        return list;
    }
}
