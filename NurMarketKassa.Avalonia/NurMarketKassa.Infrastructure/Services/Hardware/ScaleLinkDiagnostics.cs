using System.Net;
using System.Net.Sockets;

namespace NurMarketKassa.Services.Hardware;

/// <summary>Итог проверки связи с весами по адресу.</summary>
public enum ScaleLinkVerdict
{
    /// <summary>Порт весов ответил — по этому адресу можно отправлять товары.</summary>
    PortAnswers,
    /// <summary>По адресу кто-то есть (ping или запись в ARP), но порт весов закрыт — это не весы или они в другом режиме.</summary>
    PortClosedDeviceAlive,
    /// <summary>Никто не отвечает.</summary>
    NobodyThere,
}

/// <summary>Почему найденное устройство не похоже на весы.</summary>
public enum NotScaleHint
{
    /// <summary>Похоже на весы (ответил протокол или открыт порт весов) — предупреждать не о чем.</summary>
    None,
    /// <summary>MAC «локально назначенный» — телефон, ноутбук, точка доступа.</summary>
    RandomMac,
    /// <summary>Это шлюз (роутер).</summary>
    Gateway,
    /// <summary>Порты весов (5001, 4001, UDP Штрих) закрыты — отвечает какое-то другое устройство.</summary>
    PortsClosed,
}

/// <summary>
/// 2026-12-20 (журнал клиента, мясной магазин, Rongta): «проверка связи» писала «связь есть» по одному ping, хотя по адресу
/// отвечал телефон/роутер (MAC 66:07:52:…, порт весов закрыт) — а отправка товаров на весы не шла. Здесь — чистые функции без
/// сети и окон (их проверяют тесты): итог проверки, «похоже ли на весы», список подсетей для поиска и память «по какому адресу
/// отправка последний раз прошла».
/// </summary>
public static class ScaleLinkDiagnostics
{
    /// <summary>Не больше стольких подсетей за один поиск (время ограничено: каждая ~3–10 с).</summary>
    public const int MaxScanSubnets = 6;

    /// <summary>Общий предел поиска по всем сетям компьютера, секунд; после него остальные подсети пропускаются.</summary>
    public const int ScanBudgetSeconds = 90;

    // ------------------------------------------------------------------ проверка связи

    public static ScaleLinkVerdict Classify(bool pingOk, bool portAnswered, string? mac) =>
        portAnswered ? ScaleLinkVerdict.PortAnswers
        : pingOk || !string.IsNullOrEmpty(mac) ? ScaleLinkVerdict.PortClosedDeviceAlive
        : ScaleLinkVerdict.NobodyThere;

    /// <summary>MAC локально назначенный (случайный) — так делают телефоны и точки доступа, весы — нет.</summary>
    public static bool IsPhoneLikeMac(string? mac) =>
        !string.IsNullOrEmpty(mac) && ScaleNetworkScanner.IsLocallyAdministered(mac);

    /// <summary>Текст проверки связи Rongta: успех — только если порт весов ответил. ping + закрытый порт — не успех.</summary>
    public static (bool Ok, string Message) RongtaMessage(
        string ip, int port, bool pingOk, long rtt, bool portAnswered, bool portConnected, string? mac, string? lastGoodIp, bool directSending = true)
    {
        var (ok, message) = RongtaCore(ip, port, pingOk, rtt, portAnswered, portConnected, mac, lastGoodIp);
        // Способ отправки «через файл/RLS1000» порт 4001 не использует: честно говорим, что эта проверка смотрит именно его.
        if (!ok && !directSending)
        {
            // 2026-12-21 (проверка 1.18.15): при отправке через RLS1000 закрытый порт 4001 — норма, не называем устройство «НЕ весы».
            if (Classify(pingOk, portAnswered, mac) == ScaleLinkVerdict.PortClosedDeviceAlive && !portConnected)
            {
                var seen = string.Join(", ", new[] { pingOk ? $"ping {rtt} " + Tr.T("мс", "мс", "ms", "ms", "ms") : null, string.IsNullOrEmpty(mac) ? null : "MAC " + mac }.Where(s => s is not null));
                message = Tr.T($"По адресу {ip} устройство на связи ({seen}). Порт прямой отправки {port} закрыт.",
                    $"{ip} дареги боюнча түзмөк байланышта ({seen}). Түз жөнөтүү порту {port} жабык.",
                    $"A device is reachable at {ip} ({seen}). The direct-send port {port} is closed.",
                    $"{ip} adresinde cihaz erişilebilir ({seen}). Doğrudan gönderim portu {port} kapalı.",
                    $"{ip} manzilida qurilma aloqada ({seen}). To‘g‘ridan-to‘g‘ri yuborish porti {port} yopiq.");
            }
            message += " " + Tr.T("Сейчас выбран способ отправки не «напрямую по сети» (через RLS1000/файл) — эта проверка смотрит порт прямой отправки; связь с RLS1000 проверяйте в самой программе (F12).",
                "Азыр жөнөтүү жолу «тармак аркылуу түз» эмес (RLS1000/файл аркылуу) — бул текшерүү түз жөнөтүү портун карайт; RLS1000 менен байланышты программанын өзүндө (F12) текшериңиз.",
                "The send method is currently not “directly over the network” (via RLS1000/file) — this check looks at the direct-send port; check the RLS1000 link in the program itself (F12).",
                "Gönderim yöntemi şu an «doğrudan ağ üzerinden» değil (RLS1000/dosya ile) — bu kontrol doğrudan gönderim portuna bakar; RLS1000 bağlantısını programın kendisinde (F12) kontrol edin.",
                "Yuborish usuli hozir «to‘g‘ridan-to‘g‘ri tarmoq orqali» emas (RLS1000/fayl orqali) — bu tekshiruv to‘g‘ridan-to‘g‘ri yuborish portini ko‘radi; RLS1000 bilan aloqani dasturning o‘zida (F12) tekshiring.");
        }
        return (ok, message);
    }

    private static (bool Ok, string Message) RongtaCore(
        string ip, int port, bool pingOk, long rtt, bool portAnswered, bool portConnected, string? mac, string? lastGoodIp)
    {
        var verdict = Classify(pingOk, portAnswered, mac);
        var macPart = string.IsNullOrEmpty(mac) ? "" : ", MAC " + mac;
        switch (verdict)
        {
            case ScaleLinkVerdict.PortAnswers:
                // 2026-12-21: с заглавной — текст показывается сам по себе, без префикса.
                return (true, Tr.T($"Весы ответили по порту {port} ({ip}{macPart}) — можно отправлять товары.",
                    $"Тараза {port} порту боюнча жооп берди ({ip}{macPart}) — товарларды жөнөтсө болот.",
                    $"The scale answered on port {port} ({ip}{macPart}) — you can send goods.",
                    $"Tartı {port} portundan yanıt verdi ({ip}{macPart}) — ürün gönderebilirsiniz.",
                    $"Tarozi {port} porti orqali javob berdi ({ip}{macPart}) — tovarlarni yuborish mumkin."));
            case ScaleLinkVerdict.PortClosedDeviceAlive:
                var parts = new List<string>();
                if (pingOk)
                    parts.Add($"ping {rtt} " + Tr.T("мс", "мс", "ms", "ms", "ms"));
                if (!string.IsNullOrEmpty(mac))
                    parts.Add("MAC " + mac);
                var seen = string.Join(", ", parts);
                var text = portConnected
                    ? Tr.T($"по адресу {ip} порт {port} открыт, но весы не ответили на чтение — возможно, они заняты другой программой (RLS1000). Отправка не проверена.",
                        $"{ip} дареги боюнча {port} порту ачык, бирок тараза окууга жооп берген жок — балким, башка программа (RLS1000) менен бош эмес. Жөнөтүү текшерилген жок.",
                        $"at {ip} port {port} is open but the scale did not answer the read — it may be busy with another program (RLS1000). Sending was not verified.",
                        $"{ip} adresinde {port} portu açık ama tartı okumaya yanıt vermedi — başka bir programla (RLS1000) meşgul olabilir. Gönderim doğrulanmadı.",
                        $"{ip} manzilida {port} porti ochiq, lekin tarozi o‘qishga javob bermadi — ehtimol boshqa dastur (RLS1000) bilan band. Yuborish tekshirilmadi.")
                    : Tr.T($"По адресу {ip} отвечает устройство ({seen}), но это НЕ весы: порт весов {port} закрыт — товары на такой адрес не уйдут.",
                        $"{ip} дареги боюнча түзмөк жооп берет ({seen}), бирок бул тараза ЭМЕС: тараза порту {port} жабык — мындай дарекке товарлар кетпейт.",
                        $"A device answers at {ip} ({seen}), but it is NOT a scale: the scale port {port} is closed — goods will not be sent to this address.",
                        $"{ip} adresinde bir cihaz yanıt veriyor ({seen}) ama bu tartı DEĞİL: tartı portu {port} kapalı — ürünler bu adrese gitmez.",
                        $"{ip} manzilida qurilma javob beradi ({seen}), lekin bu tarozi EMAS: tarozi porti {port} yopiq — tovarlar bunday manzilga ketmaydi.");
                if (IsPhoneLikeMac(mac))
                {
                    text += " " + Tr.T("MAC «случайный» (локально назначенный) — так делают телефоны, точки доступа и роутеры, у весов такого не бывает.",
                        "MAC «кокустук» (локалдуу дайындалган) — муну телефондор, жеткиликтүү чекиттер жана роутерлер кылат, таразада мындай болбойт.",
                        "The MAC is “random” (locally administered) — phones, access points and routers do that; scales do not.",
                        "MAC «rastgele» (yerel atanmış) — telefonlar, erişim noktaları ve yönlendiriciler böyle yapar; tartılarda olmaz.",
                        "MAC «tasodifiy» (mahalliy tayinlangan) — telefonlar, kirish nuqtalari va routerlar shunday qiladi; tarozida bunday bo‘lmaydi.");
                }
                text += LastGoodHint(lastGoodIp, ip);
                return (false, text);
            default:
                return (false, Tr.T($"По адресу {ip} никто не отвечает: проверьте адрес на весах, кабель и что весы включены.",
                    $"{ip} дареги боюнча эч ким жооп бербейт: таразадагы даректи, кабелди жана тараза күйүк экенин текшериңиз.",
                    $"Nobody answers at {ip}: check the address on the scale, the cable and that the scale is on.",
                    $"{ip} adresinde yanıt veren yok: tartıdaki adresi, kabloyu ve tartının açık olduğunu kontrol edin.",
                    $"{ip} manzilida hech kim javob bermayapti: tarozidagi manzilni, kabelni va tarozi yoqilganini tekshiring.")
                    + LastGoodHint(lastGoodIp, ip));
        }
    }

    /// <summary>« Раньше отправка проходила на 192.168.1.87 — попробуйте его.» Пусто, если такого адреса нет или он совпадает с текущим.</summary>
    public static string LastGoodHint(string? lastGoodIp, string currentIp)
    {
        if (string.IsNullOrWhiteSpace(lastGoodIp) || string.Equals(lastGoodIp.Trim(), currentIp?.Trim(), StringComparison.Ordinal))
            return "";
        return " " + Tr.T($"Раньше отправка на весы проходила по адресу {lastGoodIp} — попробуйте вписать его.",
            $"Мурда таразага жөнөтүү {lastGoodIp} дареги боюнча өткөн — ошону жазып көрүңүз.",
            $"Sending to the scale used to work at {lastGoodIp} — try entering it.",
            $"Daha önce tartıya gönderim {lastGoodIp} adresinde çalışıyordu — onu girmeyi deneyin.",
            $"Ilgari taroziga yuborish {lastGoodIp} manzilida o‘tgan — shuni kiritib ko‘ring.");
    }

    // ------------------------------------------------------------------ «похоже ли на весы»

    /// <summary>Устройство похоже на весы: ответил протокол Штрих или открыт порт весов (Rongta/TM). Ping и ARP сами по себе — не признак.</summary>
    public static bool LooksLikeScale(ScaleNetworkDevice d) =>
        d.Guess != ScaleDeviceGuess.Unknown || d.ShtrikhInfo is not null || d.Tcp5001Open == true || d.TmPortOpen == true;

    public static NotScaleHint ExplainNotScale(ScaleNetworkDevice d)
    {
        if (LooksLikeScale(d))
            return NotScaleHint.None;
        if (d.IsGateway)
            return NotScaleHint.Gateway;
        if (d.IsRandomMac || IsPhoneLikeMac(d.Mac))
            return NotScaleHint.RandomMac;
        return NotScaleHint.PortsClosed;
    }

    /// <summary>Предупреждение при выборе адреса, который не похож на весы (null — предупреждать не о чем).</summary>
    public static string? NotScaleWarning(ScaleNetworkDevice d)
    {
        var hint = ExplainNotScale(d);
        if (hint == NotScaleHint.None)
            return null;
        var main = Tr.T($"По адресу {d.Ip} отвечает устройство, но это не весы: порт весов закрыт.",
            $"{d.Ip} дареги боюнча түзмөк жооп берет, бирок бул тараза эмес: тараза порту жабык.",
            $"A device answers at {d.Ip}, but it is not a scale: the scale port is closed.",
            $"{d.Ip} adresinde bir cihaz yanıt veriyor ama bu tartı değil: tartı portu kapalı.",
            $"{d.Ip} manzilida qurilma javob beradi, lekin bu tarozi emas: tarozi porti yopiq.");
        var why = hint switch
        {
            NotScaleHint.Gateway => Tr.T(" Это роутер (шлюз).", " Бул роутер (шлюз).", " This is the router (gateway).", " Bu yönlendirici (ağ geçidi).", " Bu router (shlyuz)."),
            NotScaleHint.RandomMac => Tr.T(" MAC случайный — похоже на телефон, точку доступа или роутер.", " MAC кокустук — телефонго, жеткиликтүү чекитке же роутерге окшойт.", " The MAC is random — looks like a phone, access point or router.", " MAC rastgele — telefon, erişim noktası veya yönlendiriciye benziyor.", " MAC tasodifiy — telefon, kirish nuqtasi yoki routerga o‘xshaydi."),
            _ => "",
        };
        return main + why + " " + Tr.T("Товары на такой адрес не уйдут. Записать всё равно?",
            "Мындай дарекке товарлар кетпейт. Баары бир жазамбы?",
            "Goods will not be sent to such an address. Save it anyway?",
            "Ürünler böyle bir adrese gitmez. Yine de kaydedilsin mi?",
            "Tovarlar bunday manzilga ketmaydi. Baribir yozaymi?");
    }

    // ------------------------------------------------------------------ подсети для поиска

    private static readonly string[] VirtualAdapterMarks =
    {
        "vethernet", "vmware", "virtualbox", "vbox", "hyper-v", "bluetooth", "loopback", "isatap", "teredo",
        "npcap", "wsl", "docker", "tap-windows", "tailscale", "zerotier", "hamachi", "radmin", "pseudo",
    };

    /// <summary>Виртуальные/служебные адаптеры (VMware, Hyper-V, Bluetooth, «точка доступа» Windows и т. п.) — весов за ними нет.</summary>
    public static bool IsVirtualAdapterName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        if (VirtualAdapterMarks.Any(m => name.Contains(m, StringComparison.OrdinalIgnoreCase)))
            return true;
        // «Подключение по локальной сети* 3» / «Local Area Connection* 3» — Wi-Fi Direct и мобильный хот-спот Windows.
        return name.StartsWith("Local Area Connection*", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("Подключение по локальной сети*", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Какие подсети проверять при «Все сети этого компьютера»: без виртуальных адаптеров и 127.x, без повторов
    /// (одна сеть на двух адаптерах — один раз), 169.254.x.x — в конце, не больше <paramref name="max"/>.</summary>
    public static IReadOnlyList<LocalSubnet> SelectScanSubnets(IReadOnlyList<LocalSubnet> all, int max = MaxScanSubnets)
    {
        var seen = new HashSet<uint>();
        var normal = new List<LocalSubnet>();
        var linkLocal = new List<LocalSubnet>();
        foreach (var s in all)
        {
            if (IsVirtualAdapterName(s.AdapterName) || IPAddress.IsLoopback(s.LocalAddress))
                continue;
            if (s.LocalAddress.AddressFamily != AddressFamily.InterNetwork)
                continue;
            if (!seen.Add(s.FirstHost))
                continue;
            if (s.LocalAddress.GetAddressBytes() is [169, 254, ..])
                linkLocal.Add(s);
            else
                normal.Add(s);
        }
        return normal.Concat(linkLocal).Take(Math.Max(1, max)).ToList();
    }

    // ------------------------------------------------------------------ «по какому адресу отправка последний раз прошла»

    private static readonly object LastGoodLock = new();

    private static string DefaultLastGoodPath => Path.Combine(AppPaths.Local, AppMode.DataFolderName, "scale-last-good.txt");

    /// <summary>Запоминает адрес, по которому порт весов ответил или отправка прошла. Файл мелкий, ошибки записи не мешают работе.</summary>
    public static void RememberGoodAddress(string brand, string ip, string? path = null)
    {
        if (string.IsNullOrWhiteSpace(brand) || !IPAddress.TryParse(ip?.Trim(), out _))
            return;
        try
        {
            path ??= DefaultLastGoodPath;
            lock (LastGoodLock)
            {
                var map = ReadMap(path);
                map[brand.Trim().ToLowerInvariant()] = ip.Trim();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllLines(path, map.Select(kv => kv.Key + "=" + kv.Value));
            }
        }
        catch (Exception)
        {
            // Подсказка необязательная — не мешаем отправке.
        }
    }

    public static string? LastGoodAddress(string brand, string? path = null)
    {
        try
        {
            lock (LastGoodLock)
                return ReadMap(path ?? DefaultLastGoodPath).TryGetValue(brand.Trim().ToLowerInvariant(), out var ip) ? ip : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Dictionary<string, string> ReadMap(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path))
            return map;
        foreach (var line in File.ReadAllLines(path))
        {
            var i = line.IndexOf('=');
            if (i > 0 && IPAddress.TryParse(line[(i + 1)..].Trim(), out _))
                map[line[..i].Trim()] = line[(i + 1)..].Trim();
        }
        return map;
    }
}
