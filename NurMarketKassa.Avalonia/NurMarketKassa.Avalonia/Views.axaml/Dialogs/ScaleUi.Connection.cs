using System.Globalization;
using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>Уровень подсказки к адресу весов: нет адреса / всё хорошо / похоже на ошибку / точно ошибка.</summary>
internal enum ScaleIpLevel
{
    None,
    Ok,
    Warning,
    Error,
}

/// <summary>Последняя проверка связи с весами марки (живёт до закрытия кассы).</summary>
internal sealed record ScaleCheckState(DateTime At, bool Ok, string Ip, string Message);

// 2026-09-28, редизайн «Весы с печатью этикеток» (просьба владельца «сделай нормальными настройки
// отправки на весы»). На скриншоте владелец ввёл адрес TM-30F «192.169.0.150» (опечатка 192.168)
// в поля «Сетевые весы», которые на самом деле принадлежали Штрих-ПРИНТ, — интерфейс путал. Здесь
// общее для Настроек → Весы и окна «Весы»: название марки, адрес и способ отправки одной строкой,
// проверка адреса (опечатка, не локальная сеть, не та подсеть) и «Проверить связь» по марке.
internal static partial class ScaleUi
{
    /// <summary>Марка из настроек, приведённая к одному из четырёх значений.</summary>
    public static string NormalizeBrand(string? brand) => brand switch
    {
        BrandRongta => BrandRongta,
        BrandAi => BrandAi,
        BrandTm => BrandTm,
        BrandShtrikhPc => BrandShtrikhPc, // 2026-11-06: весы Штрих РС-200 (обмен файлами)
        BrandCas => BrandCas, // 2026-11-13: весы CAS
        BrandMassaK => BrandMassaK, // 2026-11-13: весы Масса-К (серии R/SL)
        _ => BrandShtrikh,
    };

    /// <summary>Полное название марки для карточек и шапки окна «Весы». Штрих-М назван по модели
    /// весов (ШТРИХ-ПРИНТ) — так написано на самих весах, владелец искал именно это слово.</summary>
    public static string LabelBrandTitle(string brand) => NormalizeBrand(brand) switch
    {
        BrandRongta => "Rongta",
        BrandTm => "TM-30F (Dahua)",
        BrandMassaK => L("Масса-К (серии R, SL)", "Масса-К (R, SL сериялары)", "Massa-K (R, SL series)", "Massa-K (R, SL serisi)", "Massa-K (R, SL seriyalari)"), // 2026-11-13
        BrandAi => L("AI весы", "AI тараза", "AI scales", "AI tartı", "AI tarozi"),
        BrandCas => CasScaleSettings.ModelTitle(CasScaleSettings.Current.Model), // 2026-11-13: «CAS CL5000J» и т. п.
        BrandShtrikhPc => L("Штрих РС-200 (Штрих-М)", "Штрих РС-200 (Штрих-М)", "Shtrih RS-200 (Shtrih-M)", "Shtrih RS-200 (Shtrih-M)", "Shtrix RS-200 (Shtrix-M)"),
        _ => L("Штрих-ПРИНТ (Штрих-М)", "Штрих-ПРИНТ (Штрих-М)", "Shtrih-PRINT (Shtrih-M)", "Shtrih-PRINT (Shtrih-M)", "Shtrix-PRINT (Shtrix-M)"),
    };

    /// <summary>Порт весов марки из настроек (у AI-весов порта нет).</summary>
    public static int PortOf(string brand)
    {
        var prefs = UserPreferences.Instance;
        return NormalizeBrand(brand) switch
        {
            // 2026-09-30: напрямую касса говорит с Rongta на порту 4001 (протокол Dahua).
            BrandRongta => prefs.RongtaDirectLan ? DahuaTmProtocol.DefaultPort : prefs.RongtaScalePort,
            BrandTm => prefs.TmScalePort,
            BrandMassaK => prefs.MassaKScalePort, // 2026-11-13
            BrandAi => 0,
            BrandCas => CasScaleSettings.Current.IsNetwork ? CasScaleSettings.Current.Port : 0, // 2026-11-13: у «файловых» моделей CAS порта нет
            BrandShtrikhPc => 0, // 2026-11-06: у РС-200 нет сетевого порта — общая папка
            _ => prefs.ScaleLanPort,
        };
    }

    /// <summary>Как касса отправляет товары на весы этой марки — одной фразой.</summary>
    public static string RouteText(string brand)
    {
        var prefs = UserPreferences.Instance;
        return NormalizeBrand(brand) switch
        {
            BrandRongta when prefs.RongtaDirectLan => L("напрямую по сети", "тармак аркылуу түз", "directly over the network", "doğrudan ağ üzerinden", "to‘g‘ridan-to‘g‘ri tarmoq orqali"),
            BrandRongta => string.Equals(prefs.RongtaDataSource, "server", StringComparison.OrdinalIgnoreCase)
                ? L($"свой сервер кассы, порт {prefs.RongtaServerPort}", $"кассанын өз сервери, {prefs.RongtaServerPort} порт", $"till's own server, port {prefs.RongtaServerPort}", $"kasanın kendi sunucusu, port {prefs.RongtaServerPort}", $"kassaning o‘z serveri, {prefs.RongtaServerPort} port")
                : L("через сайт и программу RLS1000", "сайт жана RLS1000 программасы аркылуу", "via the website and RLS1000", "site ve RLS1000 programı üzerinden", "sayt va RLS1000 dasturi orqali"),
            BrandTm => L("напрямую по сети", "тармак аркылуу түз", "directly over the network", "doğrudan ağ üzerinden", "to‘g‘ridan-to‘g‘ri tarmoq orqali"),
            BrandMassaK => L("напрямую по сети", "тармак аркылуу түз", "directly over the network", "doğrudan ağ üzerinden", "to‘g‘ridan-to‘g‘ri tarmoq orqali"), // 2026-11-13
            BrandAi => L("файл для программы весов", "тараза программасы үчүн файл", "file for the scale's software", "tartı programı için dosya", "tarozi dasturi uchun fayl"),
            BrandCas when CasScaleSettings.Current.IsNetwork => L("напрямую по сети (не проверено на весах)", "тармак аркылуу түз (таразада текшерилген эмес)", "directly over the network (not verified on a scale)", "doğrudan ağ üzerinden (tartıda doğrulanmadı)", "to‘g‘ridan-to‘g‘ri tarmoq orqali (tarozida tekshirilmagan)"), // 2026-11-13
            BrandCas => L("файл для CL-Works", "CL-Works үчүн файл", "file for CL-Works", "CL-Works için dosya", "CL-Works uchun fayl"), // 2026-11-13
            BrandShtrikhPc => L("файлом через общую папку весов", "таразанын жалпы папкасы аркылуу файл менен", "as a file via the scale's shared folder", "tartının paylaşımlı klasörü üzerinden dosyayla", "tarozining umumiy papkasi orqali fayl bilan"),
            _ => prefs.ShtrikhDirectLan
                ? L("напрямую по сети", "тармак аркылуу түз", "directly over the network", "doğrudan ağ üzerinden", "to‘g‘ridan-to‘g‘ri tarmoq orqali")
                : L("через сервер NurCRM", "NurCRM сервери аркылуу", "via the NurCRM server", "NurCRM sunucusu üzerinden", "NurCRM serveri orqali"),
        };
    }

    /// <summary>«192.168.0.50:1111 · напрямую по сети» — адрес весов и способ отправки.</summary>
    public static string AddressLine(string brand)
    {
        brand = NormalizeBrand(brand);
        if (brand == BrandAi)
            return RouteText(brand);
        if (brand == BrandCas && !CasScaleSettings.Current.IsNetwork)
            return LabelBrandTitle(brand) + " · " + RouteText(brand); // 2026-11-13: CAS без сети — только модель и путь
        if (brand == BrandShtrikhPc)
        {
            // 2026-11-06: вместо «IP:порт» — путь общей папки обмена
            var folder = IpOf(brand).Trim();
            return (folder.Length == 0
                       ? L("папка обмена не задана", "алмашуу папкасы коюлган эмес", "exchange folder not set", "alışveriş klasörü ayarlanmamış", "almashuv papkasi belgilanmagan")
                       : folder) + " · " + RouteText(brand);
        }
        var ip = IpOf(brand).Trim();
        var address = ip.Length == 0
            ? L("адрес не задан", "дарек коюлган эмес", "address not set", "adres girilmemiş", "manzil kiritilmagan")
            : ip + ":" + PortOf(brand).ToString(CultureInfo.InvariantCulture);
        return address + " · " + RouteText(brand);
    }

    // ------------------------------------------------------------------ проверка адреса

    private static IReadOnlyList<LocalSubnet>? _subnetsCache;
    private static DateTime _subnetsAt;

    /// <summary>Сети компьютера. Кэш на 30 секунд: подсказка к адресу пересчитывается на
    /// каждое нажатие клавиши, а опрос адаптеров Windows — не бесплатный.</summary>
    private static IReadOnlyList<LocalSubnet> LocalSubnets()
    {
        if (_subnetsCache is null || DateTime.UtcNow - _subnetsAt > TimeSpan.FromSeconds(30))
        {
            try
            {
                _subnetsCache = ScaleNetworkScanner.GetLocalSubnets();
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Весы: список сетей компьютера не получен: {ex.Message}", "SCALES");
                _subnetsCache = Array.Empty<LocalSubnet>();
            }
            _subnetsAt = DateTime.UtcNow;
        }
        return _subnetsCache;
    }

    /// <summary>Разбирает строго «a.b.c.d» (IPAddress.TryParse пропускает и «10.1» — весам
    /// такое не годится, а владелец увидел бы «адрес правильный»).</summary>
    private static bool TryParseDotted(string text, out byte[] octets)
    {
        octets = new byte[4];
        var parts = text.Split('.');
        if (parts.Length != 4)
            return false;
        for (var i = 0; i < 4; i++)
        {
            var p = parts[i];
            if (p.Length is 0 or > 3 || !p.All(char.IsDigit) || !int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n > 255)
                return false;
            octets[i] = (byte)n;
        }
        return true;
    }

    /// <summary>Подсказка к адресу весов: формат, опечатка «192.169» (частые сети — 192.168),
    /// адрес не из локальной сети, адрес не из сетей этого компьютера (тогда связи не будет, и
    /// надо «Найти в сети» или поменять адрес на весах).</summary>
    public static (ScaleIpLevel Level, string Text) CheckScaleIp(string? text)
    {
        var ip = (text ?? "").Trim();
        if (ip.Length == 0)
            return (ScaleIpLevel.None, "");

        if (!TryParseDotted(ip, out var o))
        {
            return (ScaleIpLevel.Error, L("Адрес записан неверно: нужно 4 числа от 0 до 255 через точку, например 192.168.1.50.",
                "Дарек туура эмес жазылган: чекит менен бөлүнгөн 0дөн 255ке чейинки 4 сан керек, мисалы 192.168.1.50.",
                "The address is malformed: it needs 4 numbers 0–255 separated by dots, e.g. 192.168.1.50.",
                "Adres hatalı: noktayla ayrılmış 0–255 arası 4 sayı gerekir, ör. 192.168.1.50.",
                "Manzil noto‘g‘ri yozilgan: nuqta bilan ajratilgan 0 dan 255 gacha 4 ta son kerak, masalan 192.168.1.50."));
        }

        if (o[0] == 127)
        {
            return (ScaleIpLevel.Error, L("Это адрес самого компьютера, а не весов.", "Бул компьютердин өзүнүн дареги, тараза эмес.", "This is the computer's own address, not the scale.", "Bu bilgisayarın kendi adresi, tartının değil.", "Bu kompyuterning o‘z manzili, tarozi emas."));
        }
        if (o[0] == 0 || o[0] >= 224)
        {
            return (ScaleIpLevel.Error, L("Такой адрес не может быть у весов.", "Мындай дарек тараза үчүн болбойт.", "A scale cannot have this address.", "Bir tartının böyle bir adresi olamaz.", "Tarozida bunday manzil bo‘lmaydi."));
        }

        // Главная опечатка: 192.169… вместо 192.168… (так было у владельца, 28.09).
        if (o[0] == 192 && o[1] != 168)
        {
            var guess = $"192.168.{o[2]}.{o[3]}";
            return (ScaleIpLevel.Warning, L($"Похоже на опечатку: адреса локальной сети начинаются с 192.168… Вероятно, нужно {guess}.",
                $"Ката жазылганга окшойт: жергиликтүү тармактын даректери 192.168… менен башталат. Балким, {guess} керек.",
                $"Looks like a typo: local network addresses start with 192.168… You probably meant {guess}.",
                $"Yazım hatası gibi görünüyor: yerel ağ adresleri 192.168… ile başlar. Muhtemelen {guess} olmalı.",
                $"Xato yozilganga o‘xshaydi: mahalliy tarmoq manzillari 192.168… bilan boshlanadi. Ehtimol, {guess} kerak."));
        }

        if (o[0] == 169 && o[1] == 254)
        {
            return (ScaleIpLevel.Warning, L("Это автоматический адрес (169.254…): устройство не получило адрес в сети. Задайте весам постоянный адрес.",
                "Бул автоматтык дарек (169.254…): түзмөк тармактан дарек алган жок. Таразага туруктуу дарек коюңуз.",
                "This is an automatic address (169.254…): the device did not get a network address. Give the scale a fixed address.",
                "Bu otomatik bir adres (169.254…): cihaz ağdan adres alamadı. Tartıya sabit bir adres verin.",
                "Bu avtomatik manzil (169.254…): qurilma tarmoqdan manzil olmadi. Taroziga doimiy manzil bering."));
        }

        var isPrivate = o[0] == 10 || (o[0] == 172 && o[1] is >= 16 and <= 31) || (o[0] == 192 && o[1] == 168);
        if (!isPrivate)
        {
            return (ScaleIpLevel.Warning, L("Это не адрес локальной сети. У весов в магазине адрес обычно вида 192.168.x.x или 10.x.x.x.",
                "Бул жергиликтүү тармактын дареги эмес. Дүкөндөгү тараза адатта 192.168.x.x же 10.x.x.x түрүндөгү дарек менен болот.",
                "This is not a local network address. A shop scale usually has an address like 192.168.x.x or 10.x.x.x.",
                "Bu bir yerel ağ adresi değil. Mağazadaki tartının adresi genellikle 192.168.x.x veya 10.x.x.x biçimindedir.",
                "Bu mahalliy tarmoq manzili emas. Do‘kondagi tarozi manzili odatda 192.168.x.x yoki 10.x.x.x ko‘rinishida bo‘ladi."));
        }

        if (o[3] is 0 or 255)
        {
            return (ScaleIpLevel.Warning, L($"Адрес, оканчивающийся на .{o[3]}, — это адрес всей сети, а не устройства. Проверьте последнее число.",
                $".{o[3]} менен бүткөн дарек — бүт тармактын дареги, түзмөктүкү эмес. Акыркы санды текшериңиз.",
                $"An address ending in .{o[3]} is the whole network, not a device. Check the last number.",
                $".{o[3]} ile biten adres bir cihazın değil, tüm ağın adresidir. Son sayıyı kontrol edin.",
                $".{o[3]} bilan tugagan manzil — butun tarmoq manzili, qurilmaniki emas. Oxirgi sonni tekshiring."));
        }

        var subnets = LocalSubnets();
        if (subnets.Count == 0)
        {
            return (ScaleIpLevel.Warning, L("У компьютера сейчас нет сетевых подключений — весы по сети не будут видны.",
                "Компьютерде азыр тармак туташуулары жок — тараза тармактан көрүнбөйт.",
                "The computer has no network connections right now — the scale will not be reachable.",
                "Bilgisayarın şu an ağ bağlantısı yok — tartıya ağdan ulaşılamaz.",
                "Kompyuterda hozir tarmoq ulanishlari yo‘q — tarozi tarmoqda ko‘rinmaydi."));
        }

        var number = ScaleNetworkScanner.ToNumber(new IPAddress(o));
        foreach (var s in subnets)
        {
            var prefix = Math.Clamp(s.PrefixLength, 0, 32);
            var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
            if ((number & mask) == (ScaleNetworkScanner.ToNumber(s.LocalAddress) & mask))
            {
                if (s.LocalAddress.Equals(new IPAddress(o)))
                {
                    return (ScaleIpLevel.Error, L("Это адрес самого компьютера, а не весов.", "Бул компьютердин өзүнүн дареги, тараза эмес.", "This is the computer's own address, not the scale.", "Bu bilgisayarın kendi adresi, tartının değil.", "Bu kompyuterning o‘z manzili, tarozi emas."));
                }
                return (ScaleIpLevel.Ok, L($"Та же сеть, что у подключения «{s.AdapterName}» ({s.LocalAddress}/{prefix}).",
                    $"«{s.AdapterName}» туташуусу менен бир тармак ({s.LocalAddress}/{prefix}).",
                    $"Same network as the “{s.AdapterName}” connection ({s.LocalAddress}/{prefix}).",
                    $"“{s.AdapterName}” bağlantısıyla aynı ağ ({s.LocalAddress}/{prefix}).",
                    $"«{s.AdapterName}» ulanishi bilan bir tarmoq ({s.LocalAddress}/{prefix})."));
            }
        }

        var own = string.Join(", ", subnets.Select(s => $"{s.LocalAddress}/{Math.Clamp(s.PrefixLength, 0, 32)}"));
        return (ScaleIpLevel.Warning, L($"Компьютер не в этой сети (у компьютера: {own}). Связи с такими весами не будет — нажмите «Найти в сети» или поменяйте адрес на весах.",
            $"Компьютер бул тармакта эмес (компьютерде: {own}). Мындай тараза менен байланыш болбойт — «Тармактан табуу» басыңыз же таразадагы даректи өзгөртүңүз.",
            $"The computer is not on this network (computer: {own}). There will be no link to this scale — press “Find on network” or change the address on the scale.",
            $"Bilgisayar bu ağda değil (bilgisayar: {own}). Bu tartıyla bağlantı olmaz — «Ağda bul»a basın veya tartıdaki adresi değiştirin.",
            $"Kompyuter bu tarmoqda emas (kompyuterda: {own}). Bunday tarozi bilan aloqa bo‘lmaydi — «Tarmoqda topish»ni bosing yoki tarozidagi manzilni o‘zgartiring."));
    }

    // ------------------------------------------------------------------ проверка связи

    private static readonly Dictionary<string, ScaleCheckState> LastChecks = new(StringComparer.Ordinal);

    /// <summary>Последняя проверка связи с весами марки — если адрес с тех пор не меняли.</summary>
    public static ScaleCheckState? LastCheckOf(string brand)
    {
        brand = NormalizeBrand(brand);
        return LastChecks.TryGetValue(brand, out var state) && string.Equals(state.Ip, IpOf(brand).Trim(), StringComparison.Ordinal)
            ? state
            : null;
    }

    /// <summary>«✓ Проверено в 14:32: …» / «Связь не проверялась».</summary>
    public static string LastCheckText(string brand)
    {
        var state = LastCheckOf(brand);
        if (state is null)
        {
            return L("Связь ещё не проверялась.", "Байланыш азырынча текшерилген жок.", "Connection not checked yet.", "Bağlantı henüz kontrol edilmedi.", "Aloqa hali tekshirilmagan.");
        }
        var time = state.At.ToString("HH:mm", CultureInfo.InvariantCulture);
        return (state.Ok ? "✓ " : "✗ ")
               + L($"Проверено в {time}: ", $"{time} текшерилди: ", $"Checked at {time}: ", $"{time} kontrol edildi: ", $"{time} da tekshirildi: ")
               + state.Message;
    }

    /// <summary>«Проверить связь» с весами выбранной марки по адресу из настроек. Ничего на весах
    /// не меняет: Штрих-ПРИНТ — опознание и гудок (без пароля), TM-30F — чтение PLU №1, Rongta —
    /// ping, TCP-порт и таблица ARP (своего протокола у Rongta нет).</summary>
    public static async Task<(bool Ok, string Message)> CheckConnectionAsync(string brand, CancellationToken ct = default)
    {
        brand = NormalizeBrand(brand);
        var prefs = UserPreferences.Instance;
        var ip = IpOf(brand).Trim();
        (bool Ok, string Message) result;

        if (brand == BrandAi)
        {
            return (false, L("У AI-весов нет связи с кассой: касса только готовит файл для их программы.",
                "AI таразанын кассага байланышы жок: касса алардын программасы үчүн файл гана даярдайт.",
                "AI scales have no link to the till: the till only prepares a file for their software.",
                "AI tartıların kasayla bağlantısı yok: kasa yalnızca onların programı için dosya hazırlar.",
                "AI tarozilarning kassa bilan aloqasi yo‘q: kassa faqat ularning dasturi uchun fayl tayyorlaydi."));
        }

        if (brand == BrandShtrikhPc)
            return await CheckShtrikhPcAsync(ct).ConfigureAwait(true);

        // 2026-11-13: CAS CL5500/CL5200/CL7200/LP-1.6 — файл для CL-Works, связи с весами у кассы нет; по сети проверяются только CL5000J и CL3000
        if (brand == BrandCas && !CasScaleSettings.Current.IsNetwork)
        {
            return (false, L("Эти модели CAS касса по сети не ведёт: она готовит файл для CL-Works (кнопка «Сохранить файл для CL-Works» в окне «Весы»).",
                "CAS бул моделдерин касса тармак аркылуу жүргүзбөйт: ал CL-Works үчүн файл даярдайт («Таразалар» терезесиндеги «CL-Works үчүн файлды сактоо» баскычы).",
                "The till does not talk to these CAS models over the network: it prepares a file for CL-Works (the “Save file for CL-Works” button in the “Scales” window).",
                "Kasa bu CAS modelleriyle ağ üzerinden konuşmaz: CL-Works için dosya hazırlar («Tartı» penceresindeki «CL-Works için dosyayı kaydet» düğmesi).",
                "Kassa bu CAS modellari bilan tarmoq orqali ishlamaydi: CL-Works uchun fayl tayyorlaydi («Tarozi» oynasidagi «CL-Works uchun faylni saqlash» tugmasi)."));
        }

        if (!IPAddress.TryParse(ip, out _) || ip.Count(c => c == '.') != 3)
        {
            var noIp = L("Введите IP-адрес весов, например 192.168.1.50.", "Таразанын IP-дарегин киргизиңиз, мисалы 192.168.1.50.", "Enter the scale IP address, e.g. 192.168.1.50.", "Tartı IP adresini girin, ör. 192.168.1.50.", "Tarozi IP manzilini kiriting, masalan 192.168.1.50.");
            // 2026-11-20 (ночная проверка кассы): при пустом адресе «Проверить связь» молчала — строка под кнопкой оставалась «Связь ещё не проверялась».
            // Отказ запоминается как результат проверки, и панель показывает его (LastCheckText).
            LastChecks[brand] = new ScaleCheckState(DateTime.Now, false, ip, noIp);
            return (false, noIp);
        }

        try
        {
            result = brand switch
            {
                BrandTm => await CheckTmAsync(ip, prefs.TmScalePort, ct).ConfigureAwait(true),
                BrandCas => await CheckCasAsync(ip, CasScaleSettings.Current.Port, ct).ConfigureAwait(true), // 2026-11-13
                BrandMassaK => await CheckMassaKAsync(ip, prefs.MassaKScalePort, ct).ConfigureAwait(true), // 2026-11-13
                // 2026-09-30: Rongta напрямую — то же чтение PLU №1 по протоколу Dahua (TCP 4001).
                // 2026-12-20 (журнал клиента: «связь есть», а товары не уходили): успех только если порт весов ответил, как при отправке (CheckRongtaAsync).
                BrandRongta => await CheckRongtaAsync(ip, prefs.RongtaScalePort, prefs.RongtaDirectLan, ct).ConfigureAwait(true),
                _ => await CheckShtrikhAsync(ip, prefs.ScaleLanPort, prefs.ScaleLanPassword, ct).ConfigureAwait(true),
            };
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Весы ({brand}): проверка связи {ip}: {ex}", "SCALES");
            result = (false, ServerOutageMonitor.DeviceFailureText(ex));
        }

        LastChecks[brand] = new ScaleCheckState(DateTime.Now, result.Ok, ip, result.Message);
        return result;
    }

    private static string NobodyAnswers(string ip) => L(
        $"По адресу {ip} никто не отвечает: проверьте адрес на весах, кабель и что весы включены.",
        $"{ip} дареги боюнча эч ким жооп бербейт: таразадагы даректи, кабелди жана тараза күйүк экенин текшериңиз.",
        $"Nobody answers at {ip}: check the address on the scale, the cable and that the scale is on.",
        $"{ip} adresinde yanıt veren yok: tartıdaki adresi, kabloyu ve tartının açık olduğunu kontrol edin.",
        $"{ip} manzilida hech kim javob bermayapti: tarozidagi manzilni, kabelni va tarozi yoqilganini tekshiring.");

    /// <summary>2026-11-06: «Проверить связь» с весами РС-200 — общая папка отвечает (не дольше 3 с) и в неё можно писать: создаётся и удаляется
    /// тестовый файл рядом с файлом импорта. Протокола у этих весов нет, файлы забирает их программа pcscale.exe.</summary>
    private static async Task<(bool, string)> CheckShtrikhPcAsync(CancellationToken ct)
    {
        var settings = ShtrikhPcSettings.Current;
        (bool Ok, string Message) result;
        try
        {
            var (status, detail) = await ShtrikhPcImportWriter.CheckFolderAsync(settings, ct).ConfigureAwait(true);
            result = (status == ShtrikhPcFolderCheck.Ok, PcFolderCheckText(status, detail, settings.Folder));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PosLogger.Log($"Весы Штрих РС: проверка папки {settings.Folder}: {ex.Message}", "SCALES");
            result = (false, ServerOutageMonitor.FileFailureText(ex));
        }
        LastChecks[BrandShtrikhPc] = new ScaleCheckState(DateTime.Now, result.Ok, settings.Folder, result.Message);
        return result;
    }

    private static string PcHost(string folder) => ShtrikhPcShare.IsUnc(folder) ? ShtrikhPcShare.Host(folder) : folder;

    /// <summary>Понятный текст по итогу проверки папки весов РС-200 (и записи файла).</summary>
    public static string PcFolderCheckText(ShtrikhPcFolderCheck status, string detail, string folder) => status switch
    {
        ShtrikhPcFolderCheck.Ok => L("папка весов доступна для записи — можно отправлять товары.",
            "таразанын папкасына жазууга болот — товарларды жөнөтсө болот.",
            "the scale folder is writable — you can send goods.",
            "tartı klasörüne yazılabiliyor — ürünler gönderilebilir.",
            "tarozi papkasiga yozish mumkin — tovarlarni yuborish mumkin."),
        ShtrikhPcFolderCheck.NoFolder => L("Не задан путь к общей папке весов. Впишите его, например \\\\192.168.0.10\\Shared, или путь к флешке.",
            "Таразанын жалпы папкасынын жолу коюлган эмес. Аны жазыңыз, мисалы \\\\192.168.0.10\\Shared, же флешкенин жолун.",
            "The path to the scale's shared folder is not set. Enter it, e.g. \\\\192.168.0.10\\Shared, or a USB stick path.",
            "Tartının paylaşımlı klasör yolu ayarlanmamış. Yazın, ör. \\\\192.168.0.10\\Shared veya USB bellek yolu.",
            "Tarozining umumiy papkasi yo‘li belgilanmagan. Uni yozing, masalan \\\\192.168.0.10\\Shared, yoki fleshka yo‘lini."),
        ShtrikhPcFolderCheck.NotFound => L($"Папка «{folder}» не отвечает{(detail == "timeout" ? " (3 с)" : "")}: весы выключены или не в той сети, адрес неверный либо папка Shared не открыта для общего доступа. Проверьте ping с компьютера кассы и откройте её в Проводнике.",
            $"«{folder}» папкасы жооп бербейт{(detail == "timeout" ? " (3 с)" : "")}: тараза өчүк же башка тармакта, дарек туура эмес же Shared папкасы жалпы жеткиликтүүлүккө ачык эмес. Кассанын компьютеринен ping текшерип, аны Проводникте ачыңыз.",
            $"The folder “{folder}” does not answer{(detail == "timeout" ? " (3 s)" : "")}: the scale is off or on another network, the address is wrong, or the Shared folder is not shared. Check ping from the till computer and open it in Explorer.",
            $"«{folder}» klasörü yanıt vermiyor{(detail == "timeout" ? " (3 sn)" : "")}: tartı kapalı ya da başka ağda, adres yanlış veya Shared klasörü paylaşıma açık değil. Kasa bilgisayarından ping'i kontrol edin ve Gezgin'de açın.",
            $"«{folder}» papkasi javob bermaydi{(detail == "timeout" ? " (3 s)" : "")}: tarozi o‘chiq yoki boshqa tarmoqda, manzil noto‘g‘ri yoki Shared papkasi ulashilmagan. Kassa kompyuteridan ping ni tekshiring va Provodnikda oching."),
        ShtrikhPcFolderCheck.NoConnection => L($"Нет связи с весами {PcHost(folder)}: проверьте кабель и IP (весы включены, адрес верный, с компьютера кассы проходит ping).",
            $"{PcHost(folder)} таразасы менен байланыш жок: кабелди жана IP'ни текшериңиз (тараза күйүк, дарек туура, кассанын компьютеринен ping өтөт).",
            $"No connection to the scale {PcHost(folder)}: check the cable and IP (the scale is on, the address is right, ping from the till computer works).",
            $"{PcHost(folder)} tartısıyla bağlantı yok: kabloyu ve IP'yi kontrol edin (tartı açık, adres doğru, kasa bilgisayarından ping geçiyor).",
            $"{PcHost(folder)} tarozisi bilan aloqa yo‘q: kabel va IP ni tekshiring (tarozi yoqilgan, manzil to‘g‘ri, kassa kompyuteridan ping o‘tadi)."),
        ShtrikhPcFolderCheck.BadCredentials => L("Неверный логин или пароль Windows весов. Укажите логин в виде web-scale1\\kassa (с именем компьютера весов); пароль — пользователя Windows на весах.",
            "Таразанын Windows логини же сырсөзү туура эмес. Логинди web-scale1\\kassa түрүндө жазыңыз (таразанын компьютер аты менен); сырсөз — таразадагы Windows колдонуучусунуку.",
            "Wrong Windows login or password of the scale. Enter the login as web-scale1\\kassa (with the scale computer name); the password is that of the Windows user on the scale.",
            "Tartının Windows kullanıcı adı veya şifresi yanlış. Kullanıcı adını web-scale1\\kassa biçiminde girin (tartının bilgisayar adıyla); şifre tartıdaki Windows kullanıcısının şifresi.",
            "Tarozining Windows logini yoki paroli noto‘g‘ri. Loginni web-scale1\\kassa ko‘rinishida kiriting (tarozi kompyuteri nomi bilan); parol — tarozidagi Windows foydalanuvchisiniki."),
        ShtrikhPcFolderCheck.NoAccess => L("Нет прав на запись в папку Shared — дайте папке доступ на запись для «Все» (на весах: Проводник → Shared → Свойства → Доступ) или укажите логин и пароль Windows весов.",
            "Shared папкасына жазууга укук жок — папкага «Все» үчүн жазуу мүмкүнчүлүгүн бериңиз (таразада: Проводник → Shared → Свойства → Доступ) же таразанын Windows логинин жана сырсөзүн жазыңыз.",
            "No write permission to the Shared folder — give the folder write access for “Everyone” (on the scale: Explorer → Shared → Properties → Sharing) or enter the scale's Windows login and password.",
            "Shared klasörüne yazma izni yok — klasöre «Herkes» için yazma erişimi verin (tartıda: Gezgin → Shared → Özellikler → Paylaşım) veya tartının Windows kullanıcı adı ve şifresini girin.",
            "Shared papkasiga yozish huquqi yo‘q — papkaga «Все» uchun yozish ruxsatini bering (tarozida: Provodnik → Shared → Свойства → Доступ) yoki tarozining Windows login va parolini kiriting."),
        ShtrikhPcFolderCheck.Unsupported => L("Сетевая папка доступна только в Windows; укажите локальную/смонтированную папку или сохраните файл на флешку («Сохранить файл»).",
            "Тармак папкасы Windows'то гана жеткиликтүү; жергиликтүү/туташтырылган папканы көрсөтүңүз же файлды флешкеге сактаңыз («Файлды сактоо»).",
            "A network folder is available only on Windows; give a local/mounted folder or save the file to a USB stick (“Save file”).",
            "Ağ klasörü yalnızca Windows'ta kullanılabilir; yerel/bağlanmış bir klasör belirtin veya dosyayı USB belleğe kaydedin («Dosyayı kaydet»).",
            "Tarmoq papkasi faqat Windows'da mavjud; mahalliy/ulangan papkani ko‘rsating yoki faylni fleshkaga saqlang («Faylni saqlash»)."),
        _ => L("Не удалось записать в папку весов: ", "Таразанын папкасына жазуу мүмкүн болгон жок: ", "Could not write to the scale folder: ", "Tartı klasörüne yazılamadı: ", "Tarozi papkasiga yozib bo‘lmadi: ") + detail,
    };

    private static async Task<(bool, string)> CheckShtrikhAsync(string ip, int port, string? password, CancellationToken ct)
    {
        try
        {
            using var scale = new ShtrikhPrintLanScaleService(ip, port, password);
            var info = await scale.TestConnectionAsync(beep: true, ct).ConfigureAwait(true);
            return (true, L("весы на связи: ", "тараза байланышта: ", "scale connected: ", "tartı bağlı: ", "tarozi aloqada: ") + info);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PosLogger.Log($"Штрих-ПРИНТ: проверка связи {ip}:{port}: {ex.Message}", "SCALES");
            // Весы молчат — выясняем, есть ли вообще устройство по адресу: это разные советы.
            var (pingOk, rtt) = await RongtaScaleSettingsWindow.PingAsync(ip).ConfigureAwait(true);
            return (false, pingOk
                ? L($"устройство {ip} отвечает на ping ({rtt} мс), но весы не ответили по UDP-порту {port}. Проверьте порт в системном меню весов (обычно 1111) и что это именно Штрих-ПРИНТ.",
                    $"{ip} түзмөгү ping'ге жооп берет ({rtt} мс), бирок тараза UDP {port} порту боюнча жооп берген жок. Таразанын системалык менюсундагы портту (адатта 1111) жана бул Штрих-ПРИНТ экенин текшериңиз.",
                    $"device {ip} answers ping ({rtt} ms) but the scale did not answer on UDP port {port}. Check the port in the scale's system menu (usually 1111) and that it is a Shtrih-PRINT.",
                    $"{ip} cihazı ping'e yanıt veriyor ({rtt} ms) ama tartı UDP {port} portundan yanıt vermedi. Tartının sistem menüsündeki portu (genellikle 1111) ve bunun Shtrih-PRINT olduğunu kontrol edin.",
                    $"{ip} qurilmasi ping'ga javob beradi ({rtt} ms), lekin tarozi UDP {port} porti orqali javob bermadi. Tarozining tizim menyusidagi portni (odatda 1111) va bu Shtrix-PRINT ekanini tekshiring.")
                : NobodyAnswers(ip));
        }
    }

    private static async Task<(bool, string)> CheckTmAsync(string ip, int port, CancellationToken ct)
    {
        var scale = DahuaTmScaleService.TryCreate(ip, port);
        if (scale is null)
            return (false, NobodyAnswers(ip));

        var result = await scale.TestConnectionAsync(ct).ConfigureAwait(true);
        PosLogger.Log($"TM-30F (Dahua): проверка связи {ip}:{port}: connected={result.Connected}, replied={result.Replied}, error={result.Error} {result.Detail}", "SCALES");
        if (result.Replied)
        {
            return (true, L($"весы на связи ({result.ConnectMs} мс) и ответили на чтение PLU №1.",
                $"тараза байланышта ({result.ConnectMs} мс) жана PLU №1 окууга жооп берди.",
                $"the scale is connected ({result.ConnectMs} ms) and answered the PLU No. 1 read.",
                $"tartı bağlı ({result.ConnectMs} ms) ve PLU No. 1 okumasına yanıt verdi.",
                $"tarozi aloqada ({result.ConnectMs} ms) va PLU №1 o‘qishga javob berdi."));
        }
        if (result.Connected)
        {
            return (false, L($"подключение к {ip}:{port} есть, но весы не ответили на чтение за 2,5 с — возможно, они заняты программой «Русский масштаб». Отправку можно пробовать, ответы видны в журнале обмена.",
                $"{ip}:{port} менен туташуу бар, бирок тараза 2,5 с ичинде окууга жооп берген жок — балким, «Русский масштаб» программасы менен бош эмес. Жөнөтүүнү сынаса болот, жооптор алмашуу журналында көрүнөт.",
                $"connected to {ip}:{port}, but the scale did not answer the read within 2.5 s — it may be busy with “Russian Scale”. You can still try sending; replies are in the exchange log.",
                $"{ip}:{port} bağlantısı var ama tartı okumaya 2,5 sn içinde yanıt vermedi — «Русский масштаб» ile meşgul olabilir. Göndermeyi deneyebilirsiniz; yanıtlar iletişim günlüğünde.",
                $"{ip}:{port} bilan ulanish bor, lekin tarozi 2,5 s ichida o‘qishga javob bermadi — ehtimol «Русский масштаб» bilan band. Yuborishni sinash mumkin, javoblar almashuv jurnalida."));
        }

        var (pingOk, rtt) = await RongtaScaleSettingsWindow.PingAsync(ip).ConfigureAwait(true);
        return (false, pingOk
            ? L($"устройство {ip} отвечает на ping ({rtt} мс), но порт {port} закрыт: это не весы, у весов другой порт или их занял «Русский масштаб» — закройте его и повторите.",
                $"{ip} түзмөгү ping'ге жооп берет ({rtt} мс), бирок {port} порт жабык: бул тараза эмес, таразанын порту башка же аны «Русский масштаб» ээлеп турат — аны жаап, кайталаңыз.",
                $"device {ip} answers ping ({rtt} ms) but port {port} is closed: it is not the scale, the scale uses another port, or “Russian Scale” holds it — close it and retry.",
                $"{ip} cihazı ping'e yanıt veriyor ({rtt} ms) ama {port} portu kapalı: bu tartı değil, tartı başka port kullanıyor ya da «Русский масштаб» tutuyor — kapatıp tekrar deneyin.",
                $"{ip} qurilmasi ping'ga javob beradi ({rtt} ms), lekin {port} port yopiq: bu tarozi emas, tarozi porti boshqa yoki uni «Русский масштаб» band qilgan — uni yopib, qayta urinib ko‘ring.")
            : NobodyAnswers(ip));
    }

    /// <summary>2026-12-12: отдел, прочитанный с весов CAS последней проверкой связи (null — не читали или не получилось). Окно настроек CAS по нему предлагает «Поставить N».</summary>
    internal static int? LastCasScaleDepartment { get; private set; }

    /// <summary>2026-11-13: «Проверить связь» с весами CAS — подключение и чтение состояния (команда «RN», ничего не записывает). НЕ ПРОВЕРЕНО на живых весах.</summary>
    private static async Task<(bool, string)> CheckCasAsync(string ip, int port, CancellationToken ct)
    {
        LastCasScaleDepartment = null;
        var scale = CasScaleService.TryCreate(ip, port);
        if (scale is null)
            return (false, NobodyAnswers(ip));

        var result = await scale.ReadStatusAsync(ct).ConfigureAwait(true);
        PosLogger.Log($"CAS: проверка связи {ip}:{port}: error={result.Error} {result.Detail}", "SCALES");
        if (result.Ok)
        {
            var s = result.Status;
            // 2026-12-12: отдел, который сейчас выбран на весах, — весы CAS ищут товар только в нём; не совпал с настройкой кассы → после отправки «данных нет»
            var deptNote = "";
            if (s is { Department: >= CasScaleSettings.DepartmentMin and <= CasScaleSettings.DepartmentMax })
            {
                LastCasScaleDepartment = s.Department;
                var mine = CasScaleSettings.Current.Department;
                deptNote = s.Department == mine
                    ? L($" Текущий отдел весов: {s.Department} — совпадает с настройкой.", $" Таразадагы учурдагы бөлүм: {s.Department} — жөндөө менен дал келет.", $" Current department on the scale: {s.Department} — matches the setting.", $" Tartıdaki geçerli reyon: {s.Department} — ayarla aynı.", $" Tarozidagi joriy bo‘lim: {s.Department} — sozlamaga mos.")
                    : L($" Текущий отдел весов: {s.Department}. ⚠ В настройке «Отдел на весах» указан {mine}: товары запишутся в отдел {mine}, а весы ищут их в отделе {s.Department} — будет «данных нет». Нажмите «Поставить {s.Department}».",
                        $" Таразадагы учурдагы бөлүм: {s.Department}. ⚠ «Таразадагы бөлүм» жөндөөсүндө {mine} көрсөтүлгөн: товарлар {mine}-бөлүмгө жазылат, ал эми тараза аларды {s.Department}-бөлүмдөн издейт — «маалымат жок» болот. «{s.Department} коюу» баскычын басыңыз.",
                        $" Current department on the scale: {s.Department}. ⚠ The “Department on the scale” setting is {mine}: goods will be written to department {mine}, but the scale looks for them in department {s.Department} — it will say “no data”. Press “Set {s.Department}”.",
                        $" Tartıdaki geçerli reyon: {s.Department}. ⚠ «Tartıdaki reyon» ayarı {mine}: ürünler {mine} numaralı reyona yazılır, tartı ise {s.Department} numaralı reyonda arar — «veri yok» der. «{s.Department} yap»a basın.",
                        $" Tarozidagi joriy bo‘lim: {s.Department}. ⚠ «Tarozidagi bo‘lim» sozlamasi {mine}: tovarlar {mine}-bo‘limga yoziladi, tarozi esa ularni {s.Department}-bo‘limdan qidiradi — «ma’lumot yo‘q» deydi. «{s.Department} qo‘yish»ni bosing.");
            }
            var extra = s is null ? "" : L($" Знаков в цене на весах: {s.PriceDecimalPoint}, в весе: {s.WeightDecimalPoint}.", $" Таразадагы баада үтүрдөн кийин: {s.PriceDecimalPoint}, салмакта: {s.WeightDecimalPoint}.", $" Decimals in price on the scale: {s.PriceDecimalPoint}, in weight: {s.WeightDecimalPoint}.", $" Tartıda fiyatta ondalık: {s.PriceDecimalPoint}, ağırlıkta: {s.WeightDecimalPoint}.", $" Tarozida narxda kasr: {s.PriceDecimalPoint}, vaznda: {s.WeightDecimalPoint}.");
            return (true, L("весы CAS на связи и ответили на чтение состояния (ничего не записано)." + extra + deptNote,
                "CAS таразасы байланышта жана абалды окууга жооп берди (эч нерсе жазылган жок)." + extra + deptNote,
                "the CAS scale is connected and answered the status read (nothing was written)." + extra + deptNote,
                "CAS tartı bağlı ve durum okumasına yanıt verdi (hiçbir şey yazılmadı)." + extra + deptNote,
                "CAS tarozi aloqada va holatni o‘qishga javob berdi (hech narsa yozilmadi)." + extra + deptNote));
        }

        if (result.Error == CasError.ConnectFailed)
        {
            var (pingOk, rtt) = await RongtaScaleSettingsWindow.PingAsync(ip).ConfigureAwait(true);
            return (false, pingOk
                ? L($"устройство {ip} отвечает на ping ({rtt} мс), но порт {port} закрыт: проверьте порт весов (меню 1913, обычно 20304) и что сеть на весах включена.",
                    $"{ip} түзмөгү ping'ге жооп берет ({rtt} мс), бирок {port} порт жабык: таразанын портун текшериңиз (1913 меню, адатта 20304) жана таразада тармак күйгүзүлгөнүн.",
                    $"device {ip} answers ping ({rtt} ms) but port {port} is closed: check the scale port (menu 1913, usually 20304) and that the network is on in the scale.",
                    $"{ip} cihazı ping'e yanıt veriyor ({rtt} ms) ama {port} portu kapalı: tartının portunu (menü 1913, genellikle 20304) ve tartıda ağın açık olduğunu kontrol edin.",
                    $"{ip} qurilmasi ping'ga javob beradi ({rtt} ms), lekin {port} port yopiq: tarozi portini (1913 menyu, odatda 20304) va tarozida tarmoq yoqilganini tekshiring.")
                : NobodyAnswers(ip));
        }

        return (false, L($"подключение к {ip}:{port} есть, но весы не ответили на чтение состояния (возможно, это другая модель CAS с другим протоколом — тогда нужен файл для CL-Works). Ответы видны в журнале обмена: {CasScaleService.ExchangeLogPath}",
            $"{ip}:{port} менен туташуу бар, бирок тараза абалды окууга жооп берген жок (балким, бул башка протоколдуу CAS модели — анда CL-Works үчүн файл керек). Жооптор алмашуу журналында: {CasScaleService.ExchangeLogPath}",
            $"connected to {ip}:{port}, but the scale did not answer the status read (it may be another CAS model with another protocol — then use the CL-Works file). Replies are in the exchange log: {CasScaleService.ExchangeLogPath}",
            $"{ip}:{port} bağlantısı var ama tartı durum okumasına yanıt vermedi (başka protokollü bir CAS modeli olabilir — o zaman CL-Works dosyası gerekir). Yanıtlar iletişim günlüğünde: {CasScaleService.ExchangeLogPath}",
            $"{ip}:{port} bilan ulanish bor, lekin tarozi holatni o‘qishga javob bermadi (balki boshqa protokolli CAS modeli — unda CL-Works uchun fayl kerak). Javoblar almashuv jurnalida: {CasScaleService.ExchangeLogPath}"));
    }

    /// <summary>2026-12-20: «Проверить связь» Rongta. Раньше успехом считался любой ответ по адресу (ping или запись в ARP) — клиент видел «связь есть»,
    /// хотя по адресу отвечал телефон (MAC «случайный», порт весов закрыт), и товары на весы не уходили. Теперь успех — только если ответил порт,
    /// по которому касса пишет товары (TCP 4001, чтение PLU №1 — ничего не меняет). Старый TCP 5001 (RLS1000) оставлен только в журнале.</summary>
    private static async Task<(bool, string)> CheckRongtaAsync(string ip, int rlsPort, bool directSending, CancellationToken ct)
    {
        var (pingOk, rtt) = await RongtaScaleSettingsWindow.PingAsync(ip).ConfigureAwait(true);
        var scale = DahuaTmScaleService.TryCreate(ip, DahuaTmProtocol.DefaultPort, DahuaTmNameCodec.Rongta);
        var check = scale is null ? null : await scale.TestConnectionAsync(ct).ConfigureAwait(true);
        var rlsTcp = await ScaleNetworkScanner.TcpPortOpenAsync(ip, rlsPort, 1500, ct).ConfigureAwait(true);
        var mac = ScaleNetworkScanner.ReadArpTable()
            .FirstOrDefault(a => a.Address == ScaleNetworkScanner.ToNumber(IPAddress.Parse(ip))).Mac;
        var answered = check?.Replied == true;
        PosLogger.Log($"Rongta: проверка связи {ip}: ping={pingOk}, tcp{DahuaTmProtocol.DefaultPort}: connected={check?.Connected == true}, replied={answered}, tcp{rlsPort}={rlsTcp}, mac={mac ?? "-"}", "SCALES");

        var last = ScaleLinkDiagnostics.LastGoodAddress("rongta");
        var result = ScaleLinkDiagnostics.RongtaMessage(ip, DahuaTmProtocol.DefaultPort, pingOk, rtt, answered, check?.Connected == true, mac, last, directSending);
        if (result.Ok)
            ScaleLinkDiagnostics.RememberGoodAddress("rongta", ip);
        return result;
    }

    // ------------------------------------------------------------------ окно настроек выбранных весов

    /// <summary>Окно настроек весов из списка (LabelScaleEditWindow): название, марка, адрес,
    /// способ отправки, категории. Без профиля — выбранные сейчас весы. Открывается кнопкой
    /// «Изменить…» из окна «Весы» и «Настроить…» в Настройки → Весы.</summary>
    public static async Task<bool> OpenLabelScaleSetupAsync(Window owner, NurMarketKassa.AvaloniaHost.Services.LabelScaleProfile? profile = null)
    {
        var window = new LabelScaleEditWindow(profile ?? NurMarketKassa.AvaloniaHost.Services.LabelScaleStore.Active);
        await window.ShowDialog(owner).ConfigureAwait(true);
        return window.Saved;
    }
}
