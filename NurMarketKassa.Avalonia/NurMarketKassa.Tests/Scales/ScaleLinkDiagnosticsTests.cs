using System.Net;
using FluentAssertions;
using NurMarketKassa.Services.Hardware;
using Xunit;

namespace NurMarketKassa.Tests.Scales;

/// <summary>2026-12-20 (журнал клиента, мясной магазин, Rongta): «связь есть» по ping при закрытом порту весов (телефон со случайным MAC), поиск только по первой сети.
/// Чистые правила без сети и окон: итог проверки связи, «похоже ли на весы», выбор подсетей для поиска, память последнего рабочего адреса.</summary>
public sealed class ScaleLinkDiagnosticsTests
{
    private static LocalSubnet Subnet(string adapter, string ip, int prefix = 24, string? gateway = null)
    {
        var address = IPAddress.Parse(ip);
        var narrowed = prefix < 24;
        var effective = narrowed ? 24 : prefix;
        var mask = uint.MaxValue << (32 - effective);
        var network = ScaleNetworkScanner.ToNumber(address) & mask;
        var broadcast = network | ~mask;
        return new LocalSubnet(adapter, address, prefix, gateway is null ? null : IPAddress.Parse(gateway), network + 1, broadcast - 1, narrowed);
    }

    private static ScaleNetworkDevice Device(string ip = "10.42.102.54", string? mac = null, bool randomMac = false, bool gateway = false,
        ScaleDeviceGuess guess = ScaleDeviceGuess.Unknown, bool? tcp5001 = null, bool? tcp4001 = null, string? shtrikh = null) =>
        new()
        {
            Ip = ip,
            IpNumber = ScaleNetworkScanner.ToNumber(IPAddress.Parse(ip)),
            Mac = mac,
            IsRandomMac = randomMac,
            IsGateway = gateway,
            Guess = guess,
            Tcp5001Open = tcp5001,
            TmPortOpen = tcp4001,
            ShtrikhInfo = shtrikh,
        };

    // ------------------------------------------------------------------ подсети для поиска

    [Fact]
    public void SelectScanSubnets_ReturnsBothRealNetworks_ThisIsTheClientCase()
    {
        // ПК клиента: 10.42.102.139 (Wi-Fi/кабель с шлюзом) и 192.168.1.1 — раньше искали только по первой.
        var all = new[] { Subnet("Wi-Fi", "10.42.102.139", gateway: "10.42.102.1"), Subnet("Ethernet", "192.168.1.1") };

        var plan = ScaleLinkDiagnostics.SelectScanSubnets(all);

        plan.Select(s => s.LocalAddress.ToString()).Should().Equal("10.42.102.139", "192.168.1.1");
    }

    [Fact]
    public void SelectScanSubnets_SkipsVirtualAdaptersLoopbackAndDuplicates()
    {
        var all = new[]
        {
            Subnet("Ethernet", "192.168.1.10"),
            Subnet("vEthernet (Default Switch)", "172.20.80.1"),
            Subnet("VMware Network Adapter VMnet8", "192.168.150.1"),
            Subnet("VirtualBox Host-Only Network", "192.168.56.1"),
            Subnet("Bluetooth Network Connection", "192.168.44.1"),
            Subnet("Подключение по локальной сети* 10", "192.168.137.1"),
            Subnet("Loopback Pseudo-Interface 1", "127.0.0.1", 8),
            Subnet("Wi-Fi", "192.168.1.55"), // та же сеть 192.168.1.0/24 на втором адаптере
            Subnet("Ethernet 2", "10.0.0.5"),
        };

        var plan = ScaleLinkDiagnostics.SelectScanSubnets(all);

        plan.Select(s => s.LocalAddress.ToString()).Should().Equal("192.168.1.10", "10.0.0.5");
    }

    [Fact]
    public void SelectScanSubnets_LinkLocalGoesLast_AndListIsBounded()
    {
        var all = new List<LocalSubnet> { Subnet("Ethernet 9", "169.254.12.3", 16) };
        for (var i = 1; i <= 10; i++)
            all.Add(Subnet("LAN " + i, $"10.{i}.0.2"));

        var plan = ScaleLinkDiagnostics.SelectScanSubnets(all);

        plan.Should().HaveCount(ScaleLinkDiagnostics.MaxScanSubnets);
        plan.Select(s => s.LocalAddress.ToString()).Should().NotContain("169.254.12.3", "при переполнении лимита автоадрес 169.254 отбрасывается первым");
        ScaleLinkDiagnostics.SelectScanSubnets(new[] { Subnet("Ethernet 9", "169.254.12.3", 16), Subnet("LAN", "10.1.0.2") })
            .Select(s => s.LocalAddress.ToString()).Should().Equal("10.1.0.2", "169.254.12.3");
    }

    [Theory]
    [InlineData("vEthernet (WSL)", true)]
    [InlineData("VMware Network Adapter VMnet1", true)]
    [InlineData("Local Area Connection* 3", true)]
    [InlineData("Ethernet", false)]
    [InlineData("Wi-Fi", false)]
    [InlineData("Ethernet 2", false)]
    public void IsVirtualAdapterName_Cases(string name, bool expected) =>
        ScaleLinkDiagnostics.IsVirtualAdapterName(name).Should().Be(expected);

    // ------------------------------------------------------------------ «не весы»

    [Fact]
    public void Phone_WithRandomMacAndClosedPorts_IsNotScale_AndWarns()
    {
        var phone = Device(mac: "66:07:52:15:D8:01", randomMac: true, tcp5001: false, tcp4001: false);

        ScaleLinkDiagnostics.LooksLikeScale(phone).Should().BeFalse();
        ScaleLinkDiagnostics.ExplainNotScale(phone).Should().Be(NotScaleHint.RandomMac);
        var warning = ScaleLinkDiagnostics.NotScaleWarning(phone);
        warning.Should().NotBeNull().And.Contain("10.42.102.54").And.Contain("не весы");
    }

    [Fact]
    public void Gateway_IsNotScale()
    {
        ScaleLinkDiagnostics.ExplainNotScale(Device("192.168.1.1", mac: "00:11:22:33:44:55", gateway: true)).Should().Be(NotScaleHint.Gateway);
    }

    [Fact]
    public void QuietDevice_WithClosedPorts_IsPortsClosed()
    {
        ScaleLinkDiagnostics.ExplainNotScale(Device(mac: "00:11:22:33:44:55", tcp5001: false, tcp4001: false)).Should().Be(NotScaleHint.PortsClosed);
    }

    [Theory]
    [InlineData(ScaleDeviceGuess.TmJhScale)]
    [InlineData(ScaleDeviceGuess.Rongta)]
    [InlineData(ScaleDeviceGuess.Shtrikh)]
    public void ScaleLikeDevices_DoNotWarn(ScaleDeviceGuess guess)
    {
        var d = Device("192.168.1.87", mac: "00:08:DC:01:02:03", guess: guess);
        ScaleLinkDiagnostics.LooksLikeScale(d).Should().BeTrue();
        ScaleLinkDiagnostics.NotScaleWarning(d).Should().BeNull();
    }

    [Fact]
    public void OpenScalePort_WithoutGuess_StillLooksLikeScale()
    {
        ScaleLinkDiagnostics.LooksLikeScale(Device(tcp4001: true)).Should().BeTrue();
        ScaleLinkDiagnostics.LooksLikeScale(Device(shtrikh: "Штрих-ПРИНТ")).Should().BeTrue();
    }

    // ------------------------------------------------------------------ проверка связи

    [Theory]
    [InlineData(true, true, "AA:BB:CC:DD:EE:FF", ScaleLinkVerdict.PortAnswers)]
    [InlineData(false, true, null, ScaleLinkVerdict.PortAnswers)]
    [InlineData(true, false, null, ScaleLinkVerdict.PortClosedDeviceAlive)]
    [InlineData(false, false, "66:07:52:15:D8:01", ScaleLinkVerdict.PortClosedDeviceAlive)]
    [InlineData(false, false, null, ScaleLinkVerdict.NobodyThere)]
    public void Classify_Cases(bool ping, bool port, string? mac, ScaleLinkVerdict expected) =>
        ScaleLinkDiagnostics.Classify(ping, port, mac).Should().Be(expected);

    [Fact]
    public void PingOnly_ClosedPort_IsNotSuccess_ClientCase()
    {
        // Журнал: ping=True, порт весов закрыт, MAC 66:07:52:15:D8:01 (локально назначенный).
        var (ok, message) = ScaleLinkDiagnostics.RongtaMessage("10.42.102.54", 4001, pingOk: true, rtt: 3, portAnswered: false, portConnected: false,
            mac: "66:07:52:15:D8:01", lastGoodIp: "192.168.1.87");

        ok.Should().BeFalse();
        message.Should().Contain("НЕ весы").And.Contain("4001").And.Contain("66:07:52:15:D8:01");
        message.Should().Contain("случайный", "MAC локально назначенный — подсказка про телефон/роутер");
        message.Should().Contain("192.168.1.87", "подсказка про последний рабочий адрес");
    }

    [Fact]
    public void PortAnswers_IsSuccess()
    {
        var (ok, message) = ScaleLinkDiagnostics.RongtaMessage("192.168.1.87", 4001, pingOk: false, rtt: 0, portAnswered: true, portConnected: true, mac: null, lastGoodIp: null);

        ok.Should().BeTrue();
        message.Should().Contain("можно отправлять");
    }

    [Fact]
    public void Nobody_IsFailure_AndSuggestsLastGood_ButNotTheSameAddress()
    {
        var (ok, message) = ScaleLinkDiagnostics.RongtaMessage("10.0.0.9", 4001, false, 0, false, false, null, "192.168.1.87");
        ok.Should().BeFalse();
        message.Should().Contain("никто не отвечает").And.Contain("192.168.1.87");

        var (_, same) = ScaleLinkDiagnostics.RongtaMessage("192.168.1.87", 4001, false, 0, false, false, null, "192.168.1.87");
        same.Should().NotContain("Раньше отправка");
    }

    [Fact]
    public void PortOpenButSilent_IsNotSuccess_AndNotCalledNotScale()
    {
        var (ok, message) = ScaleLinkDiagnostics.RongtaMessage("192.168.1.87", 4001, true, 2, false, true, "00:08:DC:01:02:03", null);

        ok.Should().BeFalse();
        message.Should().Contain("не ответили на чтение").And.NotContain("НЕ весы");
    }

    [Fact]
    public void NotDirectSending_AddsNoteOnFailureOnly()
    {
        var (_, failed) = ScaleLinkDiagnostics.RongtaMessage("10.0.0.9", 4001, true, 1, false, false, null, null, directSending: false);
        failed.Should().Contain("RLS1000");

        var (okOk, passed) = ScaleLinkDiagnostics.RongtaMessage("10.0.0.9", 4001, true, 1, true, true, null, null, directSending: false);
        okOk.Should().BeTrue();
        passed.Should().NotContain("F12");
    }

    [Fact]
    public void NotDirectSending_DeviceAlive_IsNotCalledNotScale()
    {
        // 2026-12-21: при отправке через RLS1000 закрытый порт 4001 — норма.
        var (ok, message) = ScaleLinkDiagnostics.RongtaMessage("192.168.1.87", 4001, true, 2, false, false, "00:08:DC:01:02:03", null, directSending: false);
        ok.Should().BeFalse();
        message.Should().NotContain("НЕ весы").And.Contain("на связи").And.Contain("RLS1000");
    }

    // ------------------------------------------------------------------ последний рабочий адрес

    [Fact]
    public void LastGoodAddress_IsRememberedPerBrand()
    {
        var path = Path.Combine(Path.GetTempPath(), "nm-scale-last-good-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            ScaleLinkDiagnostics.LastGoodAddress("rongta", path).Should().BeNull();

            ScaleLinkDiagnostics.RememberGoodAddress("rongta", "192.168.1.87", path);
            ScaleLinkDiagnostics.RememberGoodAddress("tm", "192.168.1.90", path);
            ScaleLinkDiagnostics.RememberGoodAddress("rongta", "not an ip", path); // мусор не пишем

            ScaleLinkDiagnostics.LastGoodAddress("rongta", path).Should().Be("192.168.1.87");
            ScaleLinkDiagnostics.LastGoodAddress("TM", path).Should().Be("192.168.1.90");
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}
