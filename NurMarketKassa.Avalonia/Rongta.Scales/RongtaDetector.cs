using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Rongta.Scales;

public enum RongtaGeneration
{
    /// <summary>Отвечает как Rongta, но поколение незнакомое. Только показываем, ничего не пишем.</summary>
    Unknown,
    /// <summary>Старая прошивка (LB1.00): RLS1100.</summary>
    V1,
    /// <summary>Новая прошивка (RONGTA_PV2.0): RLS1100C.</summary>
    V2,
}

[Flags]
public enum RongtaCan
{
    Nothing = 0,
    ReadGoods = 1,
    WriteGoods = 2,
    Prices = 4,
    Keys = 8,
    Weight = 16,
    Settings = 32,
    Label = 64,
}

/// <param name="Firmware">Что весы сказали о себе сами. Торгового названия модели они не сообщают.</param>
public sealed record RongtaDevice(IPEndPoint Address, RongtaGeneration Generation, string Firmware)
{
    public RongtaCan Can => Generation switch
    {
        RongtaGeneration.V2 => RongtaCan.ReadGoods | RongtaCan.WriteGoods | RongtaCan.Prices | RongtaCan.Keys
                               | RongtaCan.Weight | RongtaCan.Settings | RongtaCan.Label,
        RongtaGeneration.V1 => RongtaCan.ReadGoods,
        _ => RongtaCan.Nothing,
    };

    public string Title => Generation switch
    {
        RongtaGeneration.V2 => "Rongta, новое поколение",
        RongtaGeneration.V1 => "Rongta, старое поколение",
        _ => "Незнакомые весы",
    };
}

/// <summary>Узнаёт весы по ответу на приветствие, а не по названию: одна модель бывает с разными прошивками.</summary>
public static class RongtaDetector
{
    /// <summary>null: по этому адресу никто не отвечает как Rongta. Побочное действие: весы ставят часы по этому компьютеру.</summary>
    public static async Task<RongtaDevice?> ProbeAsync(IPEndPoint address, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        using var link = new RongtaLink(address, timeout ?? TimeSpan.FromMilliseconds(400), 2);
        byte[] hello;
        try
        {
            hello = await link.ExchangeAsync(RongtaWire.Hello(DateTime.Now), ct: ct).ConfigureAwait(false);
        }
        catch (RongtaOfflineException)
        {
            return null;
        }

        var text = Encoding.ASCII.GetString(hello);
        var at = text.IndexOf("RONGTA_PV", StringComparison.Ordinal);
        if (at >= 0)
        {
            var name = new string(text[at..].TakeWhile(c => c > ' ' && c < 127).ToArray());
            var known = name.StartsWith("RONGTA_PV2.", StringComparison.Ordinal);
            await ByeAsync(link, true, ct).ConfigureAwait(false);
            return new RongtaDevice(address, known ? RongtaGeneration.V2 : RongtaGeneration.Unknown, name);
        }
        if (hello.Length == 0 || hello[0] != 0x02)
            return null;

        // Старые весы подтверждают приветствие одним 02 и умеют отдать версию из блока 0xFFF.
        var firmware = "";
        try
        {
            var r = await link.ExchangeAsync(RongtaV1Session.ReadFrame(0xFFF), x => x.Length >= 259 && x[0] == 0x0E && x[1] == 0x03, ct).ConfigureAwait(false);
            firmware = Encoding.ASCII.GetString(r.Skip(3).Take(32).TakeWhile(c => c is > 0x20 and < 0x7F).ToArray());
        }
        catch (RongtaOfflineException)
        {
            // приветствие приняли, а читать не дают: поколение незнакомое
        }
        await ByeAsync(link, false, ct).ConfigureAwait(false);
        return new RongtaDevice(address, firmware.StartsWith("LB1.", StringComparison.Ordinal) ? RongtaGeneration.V1 : RongtaGeneration.Unknown,
            firmware.Length > 0 ? firmware : "версия неизвестна");
    }

    /// <summary>Ищет по всем адресам локальных сетей компьютера. Найденное отдаёт сразу, не дожидаясь конца.</summary>
    public static async Task ScanAsync(IProgress<RongtaDevice> found, CancellationToken ct = default)
    {
        using var gate = new SemaphoreSlim(48);
        var tasks = LocalHosts().Select(async ip =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (await ProbeAsync(new IPEndPoint(ip, RongtaWire.Port), TimeSpan.FromMilliseconds(300), ct).ConfigureAwait(false) is { } d)
                    found.Report(d);
            }
            catch (SocketException)
            {
                // нет пути к адресу
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    /// <summary>Адреса своих подсетей, но не шире /24: большую сеть опрашивать нельзя.</summary>
    public static IReadOnlyList<IPAddress> LocalHosts()
    {
        var all = new HashSet<uint>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211
                    or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT))
                continue;
            foreach (var a in nic.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.PrefixLength >= 16))
            {
                var b = a.Address.GetAddressBytes();
                var own = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
                var mask = uint.MaxValue << 32 - Math.Clamp(a.PrefixLength, 24, 30);
                for (var h = (own & mask) + 1; h < (own | ~mask); h++)
                    if (h != own)
                        all.Add(h);
            }
        }
        return all.Select(h => new IPAddress(new[] { (byte)(h >> 24), (byte)(h >> 16), (byte)(h >> 8), (byte)h })).ToList();
    }

    private static async Task ByeAsync(RongtaLink link, bool v2, CancellationToken ct)
    {
        try
        {
            await link.ExchangeAsync(RongtaWire.Bye(v2), ct: ct).ConfigureAwait(false);
        }
        catch (RongtaOfflineException)
        {
            // прощание не обязательно
        }
    }
}
